import { Injectable, isDevMode, signal } from '@angular/core';
import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr';
import { Subject } from 'rxjs';
import { AuditEntry, FailoverReport, SessionRecord } from '../contracts/audit';
import { ConnectToPeerCommand, DisconnectFromPeerCommand, SetRoleCommand } from '../contracts/commands';
import { FrontendClientMethods, FrontendHubMethods } from '../contracts/hub-methods';
import { MetricsReport } from '../contracts/metrics-report';
import { PeerMessage } from '../contracts/peer-message';
import {
  CreateRoomRequest,
  IceServerConfig,
  JoinResult,
  JoinRoomRequest,
  LinkStateReport,
} from '../contracts/requests';
import { NodeIdentity, RoomState } from '../contracts/room-state';
import { SignalEnvelope } from '../contracts/signal-envelope';

export type BackendCommand =
  | { type: 'connect'; command: ConnectToPeerCommand }
  | { type: 'disconnect'; command: DisconnectFromPeerCommand }
  | { type: 'setRole'; command: SetRoleCommand }
  | { type: 'roomState'; state: RoomState };

// Бекенд слухає лише 127.0.0.1. Зібраний фронтенд (ng build) віддає сам бекенд (wwwroot, вікно Electron),
// тож адреса = origin сторінки; під ng serve — порт бекенду за замовчуванням.
const DefaultBackendUrl = isDevMode() ? 'http://127.0.0.1:5150' : window.location.origin;
const RetryDelayMs = 5000;

// SignalR-клієнт до локального FrontendHubConnection. Лише транспорт: нічого не інжектить,
// вхідні команди/стан віддає CommandHandler (і ControlChannel), віддалені сигнали — PeerManager,
// PeerMessage «надіслати в мережу» — ControlChannel (через підписку).
@Injectable({ providedIn: 'root' })
export class BackendHubClient {
  // Кожне вікно = свій вузол: адреса бекенду з ?backend=http://127.0.0.1:5151 (для ng serve)
  readonly backendUrl = new URLSearchParams(window.location.search).get('backend') ?? DefaultBackendUrl;

  readonly connectionState = signal<HubConnectionState>(HubConnectionState.Disconnected);
  readonly node = signal<NodeIdentity | null>(null);
  readonly lastError = signal<string | null>(null);

  readonly commands = new Subject<BackendCommand>();
  readonly signals = new Subject<SignalEnvelope>();
  readonly toNetwork = new Subject<PeerMessage>();

  private iceServers: Promise<RTCIceServer[]> | null = null;

  private readonly connection: HubConnection = new HubConnectionBuilder()
    .withUrl(`${this.backendUrl}/hubs/frontend`)
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Information)
    .build();

  constructor() {
    this.connection.on(FrontendClientMethods.RoomStateChanged, (state: RoomState) =>
      this.commands.next({ type: 'roomState', state }),
    );
    this.connection.on(FrontendClientMethods.ConnectToPeer, (command: ConnectToPeerCommand) =>
      this.commands.next({ type: 'connect', command }),
    );
    this.connection.on(FrontendClientMethods.DisconnectFromPeer, (command: DisconnectFromPeerCommand) =>
      this.commands.next({ type: 'disconnect', command }),
    );
    this.connection.on(FrontendClientMethods.SetRole, (command: SetRoleCommand) =>
      this.commands.next({ type: 'setRole', command }),
    );
    this.connection.on(FrontendClientMethods.SignalReceived, (envelope: SignalEnvelope) =>
      this.signals.next(envelope),
    );
    this.connection.on(FrontendClientMethods.SendToNetwork, (message: PeerMessage) => this.toNetwork.next(message));

    this.connection.onreconnecting(() => this.connectionState.set(this.connection.state));
    this.connection.onreconnected(() => {
      this.connectionState.set(this.connection.state);
      this.loadNode().catch((err) => this.fail('GetNode failed', err));
    });
    this.connection.onclose(() => this.connectionState.set(this.connection.state));
  }

  async start(): Promise<void> {
    try {
      await this.connection.start();
      this.connectionState.set(this.connection.state);
      this.lastError.set(null);
      console.log('SignalR Connected.');
      await this.loadNode();
    } catch (err) {
      this.connectionState.set(this.connection.state);
      this.fail(`Cannot connect to ${this.backendUrl}`, err);
      setTimeout(() => this.start().catch((e) => this.fail('Reconnect failed', e)), RetryDelayMs);
    }
  }

  get isConnected(): boolean {
    return this.connection.state === HubConnectionState.Connected;
  }

  createRoom(request: CreateRoomRequest): Promise<RoomState> {
    return this.connection.invoke<RoomState>(FrontendHubMethods.CreateRoom, request);
  }

  joinRoom(request: JoinRoomRequest): Promise<JoinResult> {
    return this.connection.invoke<JoinResult>(FrontendHubMethods.JoinRoom, request);
  }

  leaveRoom(): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.LeaveRoom);
  }

  sendSignal(envelope: SignalEnvelope): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.SendSignal, envelope);
  }

  reportMetrics(report: MetricsReport): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.ReportMetrics, report);
  }

  // PeerMessage, адресований цьому вузлу, отриманий ControlChannel з мережі
  receiveFromNetwork(message: PeerMessage): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.ReceiveFromNetwork, message);
  }

  linkStateChanged(report: LinkStateReport): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.LinkStateChanged, report);
  }

  // Локальний журнал (SQLite): сесії, новіші першими, і події однієї сесії
  getSessions(): Promise<SessionRecord[]> {
    return this.connection.invoke<SessionRecord[]>(FrontendHubMethods.GetSessions);
  }

  getSessionEvents(sessionId: number): Promise<AuditEntry[]> {
    return this.connection.invoke<AuditEntry[]>(FrontendHubMethods.GetSessionEvents, sessionId);
  }

  reportFailover(report: FailoverReport): Promise<void> {
    return this.connection.invoke(FrontendHubMethods.ReportFailover, report);
  }

  // iceServers з конфігу бекенда (без жорстких адрес у PeerManager і ControlChannel); кешуються
  getIceServers(): Promise<RTCIceServer[]> {
    this.iceServers ??= this.connection
      .invoke<IceServerConfig[]>(FrontendHubMethods.GetIceServers)
      .then((servers) =>
        servers.map((s) => ({
          urls: s.urls,
          ...(s.username ? { username: s.username } : {}),
          ...(s.credential ? { credential: s.credential } : {}),
        })),
      )
      .catch((err: unknown) => {
        this.iceServers = null;
        throw new Error('GetIceServers failed', { cause: err });
      });
    return this.iceServers;
  }

  private async loadNode(): Promise<void> {
    this.node.set(await this.connection.invoke<NodeIdentity>(FrontendHubMethods.GetNode));
  }

  private fail(message: string, err: unknown): void {
    console.error(message, err);
    this.lastError.set(`${message}: ${err instanceof Error ? err.message : String(err)}`);
  }
}
