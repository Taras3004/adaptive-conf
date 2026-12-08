import { inject, Injectable } from '@angular/core';
import { LinkState, PeerMessageType } from '../contracts/enums';
import { InitialTtl, PeerMessage } from '../contracts/peer-message';
import { RoomState } from '../contracts/room-state';
import { BackendHubClient } from './backend-hub-client';
// Debug (було): import { shortId, waitForIceGathering } from './ice';
import { shortId, traceIce, waitForIceGathering } from './ice';
import { RoomStateService } from './room-state.service';

// Повідомлення без прямого зв'язку з адресатом пересилаються лише цих типів. Heartbeat — ніколи:
// відсутність прямого зв'язку має бути видимою, а не маскуватися пінгом через третій вузол.
const Forwardable: ReadonlySet<PeerMessageType> = new Set(['ControlSignal', 'MediaSignal', 'JoinRequest', 'JoinResult']);
const SeenTtlMs = 60_000;
const SyncIntervalMs = 3_000;
const ConnectTimeoutMs = 15_000; // зв'язок, що не відкрився, перестворює offerer
const PendingOfferTtlMs = 10_000;
// Зв'язок з вузлом, якого ще немає в RoomState (гість після ручного обміну, поки relay його не допустив),
// не закривається одразу
const UnknownPeerGraceMs = 30_000;
const MaxMessageBytes = 16 * 1024;

// Транспорт одного control-зв'язку. Справжній — RTCDataChannel; у тестах — фейк.
export interface ControlLink {
  send(data: string): void;
  close(): void;
}

interface LinkEntry {
  peerId: string;
  link: ControlLink;
  pc: RTCPeerConnection | null;
  open: boolean;
  startedAt: number;
}

interface ControlSignalPayload {
  kind: 'offer' | 'answer';
  sdp: string;
}

// Площина керування: data-only RTCPeerConnection з кожним учасником кімнати (повна сітка), один DataChannel
// `control` (ordered, reliable). Переносить PeerMessage між BackendHubClient і DataChannel-ами; без бізнес-логіки:
// Payload не розбирає (крім власних ControlSignal), про ролі й епохи не знає.
// Маршрутизація: To=null — усім прямим зв'язкам без пересилання; To=X — напряму, а без прямого зв'язку flood
// (усім, крім того, від кого прийшло, Ttl−1; Ttl=0 — відкинути); дублікати — за Id (кеш ~60 с).
// Offer control-зв'язку створює той, хто стоїть пізніше в RoomState.Participants.
@Injectable({ providedIn: 'root' })
export class ControlChannel {
  private readonly hub = inject(BackendHubClient);
  private readonly roomState = inject(RoomStateService);

  private readonly links = new Map<string, LinkEntry>();
  private readonly seen = new Map<string, number>(); // Id → коли забути
  private readonly pendingOffers = new Map<string, { message: PeerMessage; at: number }>();
  private room: RoomState | null = null;

  now: () => number = () => Date.now();

  constructor() {
    this.hub.toNetwork.subscribe((message) => this.send(message));
    this.hub.commands.subscribe((command) => {
      if (command.type === 'roomState') {
        this.sync(command.state);
      }
    });
    setInterval(() => this.sync(this.room), SyncIntervalMs);
  }

  // ---------- Від свого Backend (і власні ControlSignal) ----------

  send(message: PeerMessage): void {
    this.remember(message.id);

    if (message.to === null) {
      this.openLinks().forEach((entry) => this.transmit(entry, message));
      return;
    }

    const direct = this.links.get(message.to);
    if (direct?.open) {
      this.transmit(direct, message);
      return;
    }

    this.flood(message, null);
  }

  // ---------- Від DataChannel-ів ----------

  receive(fromPeer: string, raw: string): void {
    let message: PeerMessage;
    try {
      message = JSON.parse(raw) as PeerMessage;
    } catch (err) {
      this.roomState.log(`control: malformed message from ${shortId(fromPeer)}: ${String(err)}`);
      return;
    }

    if (typeof message.id !== 'string' || this.seen.has(message.id)) {
      return;
    }
    this.remember(message.id);

    const self = this.selfId();
    if (message.to === null || message.to === self) {
      if (message.type === 'ControlSignal') {
        this.handleControlSignal(message).catch((err: unknown) => this.fail('control signal', err));
      } else {
        this.hub.receiveFromNetwork(message).catch((err: unknown) => this.fail('ReceiveFromNetwork', err));
      }
      return;
    }

    // Не нам: напряму адресату, інакше flood
    const direct = this.links.get(message.to);
    if (direct?.open && Forwardable.has(message.type)) {
      this.transmit(direct, message);
      return;
    }

    this.flood(message, fromPeer);
  }

  // ---------- Зв'язки ----------

  // Готовий відкритий зв'язок від BootstrapService (перше ручне рукостискання)
  adopt(peerId: string, pc: RTCPeerConnection, channel: RTCDataChannel): void {
    const entry = this.addLink(peerId, pc, channel);
    entry.open = true;
    this.linkChanged(peerId, 'Open');
  }

  // Для тестів і адаптерів: зв'язок з довільним транспортом, уже відкритий
  attach(peerId: string, link: ControlLink): void {
    this.replace(peerId, { peerId, link, pc: null, open: true, startedAt: this.now() });
  }

  // Зв'язок закрито ззовні (у тестах — фейковий канал)
  detach(peerId: string): void {
    const entry = this.links.get(peerId);
    if (entry) {
      this.remove(entry, 'Closed');
    }
  }

  openPeerIds(): string[] {
    return this.openLinks().map((e) => e.peerId);
  }

  // ---------- Внутрішнє: маршрутизація ----------

  private flood(message: PeerMessage, exceptPeer: string | null): void {
    if (!Forwardable.has(message.type) || message.ttl <= 0) {
      return;
    }

    const next: PeerMessage = { ...message, ttl: message.ttl - 1 };
    this.openLinks()
      .filter((e) => e.peerId !== exceptPeer)
      .forEach((entry) => this.transmit(entry, next));
  }

  private transmit(entry: LinkEntry, message: PeerMessage): void {
    const data = JSON.stringify(message);
    if (data.length > MaxMessageBytes) {
      this.roomState.log(`control: ${message.type} too large (${data.length} B), dropped`);
      return;
    }

    try {
      entry.link.send(data);
    } catch (err) {
      this.fail(`send to ${shortId(entry.peerId)}`, err);
    }
  }

  private remember(id: string): void {
    const now = this.now();
    this.seen.set(id, now + SeenTtlMs);
    for (const [key, expires] of this.seen) {
      if (expires > now) {
        break; // Map зберігає порядок вставки: далі лише новіші
      }
      this.seen.delete(key);
    }
  }

  private openLinks(): LinkEntry[] {
    return [...this.links.values()].filter((e) => e.open);
  }

  // ---------- Внутрішнє: побудова сітки за RoomState ----------

  private sync(state: RoomState | null): void {
    const self = this.selfId();
    if (!state || !self) {
      return; // гість до JoinResult: зв'язок від BootstrapService лишається
    }
    this.room = state;

    if (state.status === 'Closed' || !state.participants.some((p) => p.id === self)) {
      [...this.links.values()].forEach((entry) => this.remove(entry, 'Closed'));
      this.pendingOffers.clear();
      return;
    }

    const ids = state.participants.map((p) => p.id);
    const now = this.now();

    for (const entry of [...this.links.values()]) {
      const gone = !ids.includes(entry.peerId) && now - entry.startedAt > UnknownPeerGraceMs;
      const stuck = !entry.open && now - entry.startedAt > ConnectTimeoutMs;
      if (gone || stuck) {
        this.remove(entry, gone ? 'Closed' : 'Failed');
      }
    }

    // Offer створює пізніший у списку: я — до всіх Active, що стоять раніше за мене
    const myIndex = ids.indexOf(self);
    state.participants.slice(0, myIndex).forEach((p) => {
      if (p.status === 'Active' && !this.links.has(p.id)) {
        this.initiate(p.id).catch((err: unknown) => this.fail(`connect to ${shortId(p.id)}`, err));
      }
    });

    // Offer-и, що прийшли раніше за стан, у якому є їхній відправник
    for (const [peerId, pending] of [...this.pendingOffers]) {
      if (now - pending.at > PendingOfferTtlMs) {
        this.pendingOffers.delete(peerId);
      } else if (ids.includes(peerId)) {
        this.pendingOffers.delete(peerId);
        this.handleControlSignal(pending.message).catch((err: unknown) => this.fail('pending offer', err));
      }
    }
  }

  private async initiate(peerId: string): Promise<void> {
    const pc = new RTCPeerConnection({ iceServers: await this.hub.getIceServers() });
    traceIce(pc, `control→${shortId(peerId)}`); // Debug
    // DataChannel — до createOffer, інакше в SDP не буде m=application
    const channel = pc.createDataChannel('control', { ordered: true });
    if (this.links.has(peerId)) {
      pc.close(); // поки чекали iceServers, зв'язок уже з'явився
      return;
    }

    const entry = this.addLink(peerId, pc, channel);
    this.roomState.log(`control: offer to ${shortId(peerId)}`);

    await pc.setLocalDescription(await pc.createOffer());
    await waitForIceGathering(pc);

    if (this.links.get(peerId) === entry && pc.localDescription) {
      this.sendControlSignal(peerId, { kind: 'offer', sdp: pc.localDescription.sdp });
    }
  }

  private async handleControlSignal(message: PeerMessage): Promise<void> {
    const signal = JSON.parse(message.payload) as ControlSignalPayload;
    const peerId = message.from;

    if (signal.kind === 'answer') {
      const entry = this.links.get(peerId);
      if (entry?.pc && entry.pc.signalingState === 'have-local-offer') {
        await entry.pc.setRemoteDescription({ type: 'answer', sdp: signal.sdp });
      }
      return;
    }

    // Offer приймаємо лише від учасника кімнати (за нього «ручається» relay, що його допустив)
    if (!this.room?.participants.some((p) => p.id === peerId)) {
      this.pendingOffers.set(peerId, { message, at: this.now() });
      return;
    }

    const existing = this.links.get(peerId);
    if (existing) {
      this.remove(existing, 'Closed'); // пір перебудовує зв'язок (напр. його сторона вважала старий мертвим)
    }

    const pc = new RTCPeerConnection({ iceServers: await this.hub.getIceServers() });
    traceIce(pc, `control←${shortId(peerId)}`); // Debug
    const entry = this.addLink(peerId, pc, null);
    pc.ondatachannel = (event) => this.bindChannel(entry, event.channel);

    await pc.setRemoteDescription({ type: 'offer', sdp: signal.sdp });
    await pc.setLocalDescription(await pc.createAnswer());
    await waitForIceGathering(pc);

    if (this.links.get(peerId) === entry && pc.localDescription) {
      this.sendControlSignal(peerId, { kind: 'answer', sdp: pc.localDescription.sdp });
    }
  }

  private sendControlSignal(peerId: string, payload: ControlSignalPayload): void {
    const self = this.selfId();
    if (!self) {
      return;
    }

    this.send({
      id: crypto.randomUUID(),
      from: self,
      to: peerId,
      type: 'ControlSignal',
      epoch: null,
      ttl: InitialTtl,
      payload: JSON.stringify(payload),
    });
  }

  private addLink(peerId: string, pc: RTCPeerConnection, channel: RTCDataChannel | null): LinkEntry {
    const entry: LinkEntry = {
      peerId,
      pc,
      open: false,
      startedAt: this.now(),
      link: { send: () => undefined, close: () => pc.close() },
    };
    this.replace(peerId, entry);

    pc.onconnectionstatechange = () => {
      if (pc.connectionState === 'failed' || pc.connectionState === 'closed') {
        this.remove(entry, pc.connectionState === 'failed' ? 'Failed' : 'Closed');
      }
    };

    if (channel) {
      this.bindChannel(entry, channel);
    }
    return entry;
  }

  private bindChannel(entry: LinkEntry, channel: RTCDataChannel): void {
    entry.link = {
      // Канал, що саме закривається (пір вийшов), мовчки пропускаємо: onclose прибере зв'язок
      send: (data) => {
        if (channel.readyState === 'open') {
          channel.send(data);
        }
      },
      close: () => {
        channel.close();
        entry.pc?.close();
      },
    };
    channel.onmessage = (event: MessageEvent<string>) => this.receive(entry.peerId, event.data);
    channel.onopen = () => {
      entry.open = true;
      this.linkChanged(entry.peerId, 'Open');
    };
    channel.onclose = () => this.remove(entry, 'Closed');
    if (channel.readyState === 'open') {
      entry.open = true;
    }
  }

  private replace(peerId: string, entry: LinkEntry): void {
    const old = this.links.get(peerId);
    if (old && old !== entry) {
      this.links.delete(peerId);
      old.link.close();
    }
    this.links.set(peerId, entry);
    this.publish();
  }

  private remove(entry: LinkEntry, state: LinkState): void {
    if (this.links.get(entry.peerId) !== entry) {
      return;
    }
    this.links.delete(entry.peerId);
    entry.link.close();
    this.linkChanged(entry.peerId, state);
  }

  private linkChanged(peerId: string, state: LinkState): void {
    this.roomState.log(`control link ${shortId(peerId)}: ${state}`);
    this.publish();
    this.hub.linkStateChanged({ peerId, state }).catch((err: unknown) => this.fail('LinkStateChanged', err));
  }

  private publish(): void {
    const links: Record<string, string> = {};
    this.links.forEach((e, id) => (links[id] = e.open ? 'open' : 'connecting'));
    this.roomState.setControlLinks(links);
  }

  private selfId(): string | null {
    return this.hub.node()?.participantId ?? null;
  }

  private fail(what: string, err: unknown): void {
    console.error(`ControlChannel ${what} failed`, err);
    this.roomState.log(`ERROR control ${what}: ${err instanceof Error ? err.message : String(err)}`);
  }
}
