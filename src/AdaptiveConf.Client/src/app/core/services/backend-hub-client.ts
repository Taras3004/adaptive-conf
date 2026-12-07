import { Injectable, signal } from '@angular/core';
import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr';
import { Subject } from 'rxjs';
import { ConnectToPeerCommand, DisconnectFromPeerCommand, SetRoleCommand } from '../contracts/commands';
import { FrontendClientMethods, FrontendHubMethods } from '../contracts/hub-methods';
import { MetricsReport } from '../contracts/metrics-report';
import { CreateRoomRequest, JoinResult, JoinRoomRequest } from '../contracts/requests';
import { NodeIdentity, RoomState } from '../contracts/room-state';
import { SignalEnvelope } from '../contracts/signal-envelope';

export type BackendCommand =
  | { type: 'connect'; command: ConnectToPeerCommand }
  | { type: 'disconnect'; command: DisconnectFromPeerCommand }
  | { type: 'setRole'; command: SetRoleCommand }
  | { type: 'roomState'; state: RoomState };

const DefaultBackendUrl = 'http://localhost:5150';
const RetryDelayMs = 5000;

// SignalR-клієнт до локального FrontendHubConnection. Лише транспорт: нічого не інжектить,
// вхідні команди/стан віддає CommandHandler, віддалені сигнали — PeerManager (через підписку).
@Injectable({ providedIn: 'root' })
export class BackendHubClient {
  // Кожне вікно = свій вузол: адреса бекенду з ?backend=http://localhost:5151
  readonly backendUrl = new URLSearchParams(window.location.search).get('backend') ?? DefaultBackendUrl;

  readonly connectionState = signal<HubConnectionState>(HubConnectionState.Disconnected);
  readonly node = signal<NodeIdentity | null>(null);
  readonly lastError = signal<string | null>(null);

  readonly commands = new Subject<BackendCommand>();
  readonly signals = new Subject<SignalEnvelope>();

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

  private async loadNode(): Promise<void> {
    this.node.set(await this.connection.invoke<NodeIdentity>(FrontendHubMethods.GetNode));
  }

  private fail(message: string, err: unknown): void {
    console.error(message, err);
    this.lastError.set(`${message}: ${err instanceof Error ? err.message : String(err)}`);
  }
}
