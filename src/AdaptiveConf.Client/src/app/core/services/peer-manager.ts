import { inject, Injectable, signal } from '@angular/core';
import { ConnectToPeerCommand } from '../contracts/commands';
import { NodeRole, SignalKind } from '../contracts/enums';
import { SignalEnvelope } from '../contracts/signal-envelope';
import { BackendHubClient } from './backend-hub-client';
import { LocalMediaService } from './local-media.service';
import { ForwardingTargets, RelayForwarder } from './relay-forwarder';
import { RoomStateService } from './room-state.service';
import { traceIce } from './ice'; // Debug

const EmptyGuid = '00000000-0000-0000-0000-000000000000';
// Offer може загубитися (напр. новий учасник ще будує control-зв'язки і маршруту до нього поки немає).
// Поки немає answer, ініціатор повторює offer (уже з зібраними ICE-кандидатами в SDP).
const OfferRetryMs = 500;
const MaxOfferRetries = 20;

// Payload сигналу (бекенд його не розбирає)
interface DescriptionPayload {
  type: RTCSdpType;
  sdp: string;
  streams?: Record<string, string>; // streamId → participantId: чиї потоки переслав relay
}

interface PeerEntry {
  peerId: string;
  pc: RTCPeerConnection;
  isInitiator: boolean;
  peerRole: NodeRole;
  pendingCandidates: RTCIceCandidateInit[];
  renegotiate: boolean;
  streamOwners: Record<string, string>;
  fallbackStream: MediaStream | null;
}

export interface PeerInfo {
  peerId: string;
  isInitiator: boolean;
  peerRole: NodeRole;
  connectionState: RTCPeerConnectionState;
}

export interface RemoteStream {
  participantId: string; // чий це потік (може бути пересланий relay)
  viaPeerId: string; // через яке з'єднання прийшов
  stream: MediaStream;
}

// Володіє медіа-RTCPeerConnection (control-зв'язки — у ControlChannel). Offer створює лише ініціатор (його призначає бекенд), тож зустрічних offer немає.
// Усі операції йдуть через одну чергу: команди, сигнали й повторні узгодження не перемішуються.
@Injectable({ providedIn: 'root' })
export class PeerManager implements ForwardingTargets {
  private readonly hub = inject(BackendHubClient);
  private readonly localMedia = inject(LocalMediaService);
  private readonly forwarder = inject(RelayForwarder);
  private readonly roomState = inject(RoomStateService);

  readonly peers = signal<PeerInfo[]>([]);
  readonly remoteStreams = signal<RemoteStream[]>([]);

  private readonly entries = new Map<string, PeerEntry>();
  private readonly bufferedSignals = new Map<string, SignalEnvelope[]>();
  private queue: Promise<void> = Promise.resolve();

  constructor() {
    this.forwarder.attach(this);
    this.hub.signals.subscribe((envelope) => this.enqueue(`signal ${envelope.kind}`, () => this.handleSignal(envelope)));
  }

  // ---------- Команди (від CommandHandler) ----------

  connect(command: ConnectToPeerCommand): Promise<void> {
    return this.enqueue('connect', () => this.doConnect(command));
  }

  disconnect(peerId: string): Promise<void> {
    return this.enqueue('disconnect', async () => this.close(peerId));
  }

  setRole(role: NodeRole): Promise<void> {
    return this.enqueue('setRole', async () => this.forwarder.setEnabled(role === 'Relay'));
  }

  connections(): { peerId: string; pc: RTCPeerConnection }[] {
    return [...this.entries.values()].map((e) => ({ peerId: e.peerId, pc: e.pc }));
  }

  // ---------- ForwardingTargets (для RelayForwarder) ----------

  peerIds(): string[] {
    return [...this.entries.keys()];
  }

  addTrack(peerId: string, track: MediaStreamTrack, stream: MediaStream): RTCRtpSender | null {
    const entry = this.entries.get(peerId);
    return entry && entry.pc.connectionState !== 'closed' ? entry.pc.addTrack(track, stream) : null;
  }

  removeSender(peerId: string, sender: RTCRtpSender): void {
    const entry = this.entries.get(peerId);
    if (entry && entry.pc.connectionState !== 'closed') {
      entry.pc.removeTrack(sender);
    }
  }

  // ---------- Внутрішнє ----------

  private enqueue(name: string, operation: () => Promise<void>): Promise<void> {
    const run = this.queue.then(operation).catch((err: unknown) => {
      console.error(`PeerManager ${name} failed`, err);
      this.roomState.log(`ERROR ${name}: ${err instanceof Error ? err.message : String(err)}`);
    });
    this.queue = run;
    return run;
  }

  private async doConnect(command: ConnectToPeerCommand): Promise<void> {
    const existing = this.entries.get(command.peerId);
    if (existing) {
      // Повтор після реконекту хабу — з'єднання вже таке, як треба
      if (existing.isInitiator === command.isInitiator && existing.peerRole === command.peerRole) {
        return;
      }
      this.close(command.peerId);
    }

    const stream = await this.localMedia.getStream();
    const pc = new RTCPeerConnection({ iceServers: await this.hub.getIceServers() });
    traceIce(pc, `media↔${command.peerId.substring(0, 8)}`); // Debug
    const entry: PeerEntry = {
      peerId: command.peerId,
      pc,
      isInitiator: command.isInitiator,
      peerRole: command.peerRole,
      pendingCandidates: [],
      renegotiate: false,
      streamOwners: {},
      fallbackStream: null,
    };
    this.entries.set(command.peerId, entry);

    pc.onicecandidate = (event) => {
      if (event.candidate) {
        this.send(entry, 'IceCandidate', JSON.stringify(event.candidate.toJSON()));
      }
    };
    pc.ontrack = (event) => this.onTrack(entry, event);
    pc.onconnectionstatechange = () => {
      this.roomState.log(`peer ${short(entry.peerId)}: ${pc.connectionState}`);
      this.publishPeers();
    };
    pc.onnegotiationneeded = () => {
      if (entry.isInitiator) {
        this.enqueue('negotiate', () => this.negotiate(entry)).catch(() => undefined);
      }
    };

    if (entry.isInitiator) {
      // Свої треки першими: перші аудіо/відео m-line — двосторонні, відповідач підставить у них свої треки
      stream.getTracks().forEach((track) => pc.addTrack(track, stream));
    }

    this.forwarder.peerAdded(entry.peerId);
    this.publishPeers();

    const buffered = this.bufferedSignals.get(entry.peerId) ?? [];
    this.bufferedSignals.delete(entry.peerId);
    for (const envelope of buffered) {
      await this.handleSignal(envelope);
    }
  }

  private async negotiate(entry: PeerEntry): Promise<void> {
    if (this.entries.get(entry.peerId) !== entry) {
      return;
    }

    const pc = entry.pc;
    if (pc.signalingState !== 'stable') {
      entry.renegotiate = true; // повторимо після answer
      return;
    }

    preferVp8(pc);
    await pc.setLocalDescription(await pc.createOffer());
    this.sendOffer(entry);
    this.roomState.log(`offer → ${short(entry.peerId)}`);
    this.scheduleOfferRetry(entry, pc.localDescription?.sdp ?? '', 1);
  }

  private sendOffer(entry: PeerEntry): void {
    const payload: DescriptionPayload = {
      type: 'offer',
      sdp: entry.pc.localDescription?.sdp ?? '',
      streams: this.forwarder.streamOwners(entry.peerId),
    };
    this.send(entry, 'Offer', JSON.stringify(payload));
  }

  private scheduleOfferRetry(entry: PeerEntry, offerSdp: string, attempt: number): void {
    setTimeout(() => {
      this.enqueue('offer retry', async () => {
        const pc = entry.pc;
        // Answer уже прийшов, з'єднання закрите або вже є новіший offer
        if (
          this.entries.get(entry.peerId) !== entry ||
          pc.signalingState !== 'have-local-offer' ||
          sessionOrigin(pc.localDescription?.sdp) !== sessionOrigin(offerSdp)
        ) {
          return;
        }

        this.sendOffer(entry);
        this.roomState.log(`offer → ${short(entry.peerId)} (retry ${attempt})`);
        if (attempt < MaxOfferRetries) {
          this.scheduleOfferRetry(entry, offerSdp, attempt + 1);
        }
      }).catch(() => undefined);
    }, OfferRetryMs);
  }

  private async handleSignal(envelope: SignalEnvelope): Promise<void> {
    if (envelope.epoch < this.roomState.epoch()) {
      this.roomState.log(`drop stale ${envelope.kind} from ${short(envelope.fromParticipantId)} (epoch ${envelope.epoch})`);
      return;
    }

    const entry = this.entries.get(envelope.fromParticipantId);
    if (!entry) {
      // Offer прийшов раніше за команду ConnectToPeer
      const buffered = this.bufferedSignals.get(envelope.fromParticipantId) ?? [];
      this.bufferedSignals.set(envelope.fromParticipantId, [...buffered, envelope]);
      return;
    }

    const pc = entry.pc;
    if (envelope.kind !== 'IceCandidate') {
      this.roomState.log(`${envelope.kind} ← ${short(entry.peerId)}`);
    }

    switch (envelope.kind) {
      case 'Offer': {
        if (entry.isInitiator) {
          this.roomState.log(`unexpected offer from ${short(entry.peerId)} ignored`);
          return;
        }
        const payload = JSON.parse(envelope.payload) as DescriptionPayload;
        // Повтор offer, на який уже відповіли
        if (pc.remoteDescription && sessionOrigin(pc.remoteDescription.sdp) === sessionOrigin(payload.sdp)) {
          return;
        }
        entry.streamOwners = { ...entry.streamOwners, ...(payload.streams ?? {}) };
        await pc.setRemoteDescription({ type: 'offer', sdp: payload.sdp });
        await this.attachLocalTracks(entry);
        preferVp8(pc);
        await pc.setLocalDescription(await pc.createAnswer());
        this.send(entry, 'Answer', JSON.stringify({ type: 'answer', sdp: pc.localDescription?.sdp ?? '' }));
        await this.flushCandidates(entry);
        break;
      }
      case 'Answer': {
        if (pc.signalingState !== 'have-local-offer') {
          return;
        }
        const payload = JSON.parse(envelope.payload) as DescriptionPayload;
        await pc.setRemoteDescription({ type: 'answer', sdp: payload.sdp });
        await this.flushCandidates(entry);
        if (entry.renegotiate) {
          entry.renegotiate = false;
          await this.negotiate(entry);
        }
        break;
      }
      case 'IceCandidate': {
        const candidate = JSON.parse(envelope.payload) as RTCIceCandidateInit;
        if (pc.remoteDescription) {
          await pc.addIceCandidate(candidate);
        } else {
          entry.pendingCandidates.push(candidate);
        }
        break;
      }
    }
  }

  // Відповідач: свої треки — у перший аудіо- і перший відеотрансивер (решта — переслані relay-ем, лише прийом)
  private async attachLocalTracks(entry: PeerEntry): Promise<void> {
    const stream = await this.localMedia.getStream();

    for (const track of stream.getTracks()) {
      const transceiver = entry.pc
        .getTransceivers()
        .find((t) => t.currentDirection !== 'stopped' && t.receiver.track.kind === track.kind);

      if (!transceiver || transceiver.sender.track) {
        continue;
      }

      await transceiver.sender.replaceTrack(track);
      transceiver.sender.setStreams(stream); // msid: relay має знати потік, щоб переслати його далі
      transceiver.direction = 'sendrecv';
    }
  }

  private async flushCandidates(entry: PeerEntry): Promise<void> {
    const candidates = entry.pendingCandidates;
    entry.pendingCandidates = [];
    for (const candidate of candidates) {
      await entry.pc.addIceCandidate(candidate);
    }
  }

  private onTrack(entry: PeerEntry, event: RTCTrackEvent): void {
    let stream = event.streams[0];
    if (!stream) {
      entry.fallbackStream ??= new MediaStream();
      entry.fallbackStream.addTrack(event.track);
      stream = entry.fallbackStream;
    }

    const owner = entry.streamOwners[stream.id] ?? entry.peerId;
    const remote: RemoteStream = { participantId: owner, viaPeerId: entry.peerId, stream };
    this.remoteStreams.update((list) => [...list.filter((r) => r.stream.id !== stream.id), remote]);

    stream.onremovetrack = () => {
      if (stream.getTracks().length === 0) {
        this.remoteStreams.update((list) => list.filter((r) => r.stream.id !== stream.id));
      }
    };

    // Relay пересилає лише те, що прийшло безпосередньо від учасника
    if (owner === entry.peerId) {
      this.forwarder.trackReceived(entry.peerId, event.track, stream);
    }
  }

  private close(peerId: string): void {
    const entry = this.entries.get(peerId);
    if (!entry) {
      return;
    }

    this.entries.delete(peerId);
    this.bufferedSignals.delete(peerId);
    entry.pc.close();
    this.forwarder.peerRemoved(peerId);
    this.remoteStreams.update((list) => list.filter((r) => r.viaPeerId !== peerId));
    this.publishPeers();
  }

  private send(entry: PeerEntry, kind: SignalKind, payload: string): void {
    const envelope: SignalEnvelope = {
      fromParticipantId: EmptyGuid, // бекенд підставляє сам
      toParticipantId: entry.peerId,
      kind,
      payload,
      epoch: this.roomState.epoch(),
    };

    this.hub.sendSignal(envelope).catch((err: unknown) => {
      console.error('SendSignal failed', err);
      this.roomState.log(`ERROR send ${kind}: ${err instanceof Error ? err.message : String(err)}`);
    });
  }

  private publishPeers(): void {
    this.peers.set(
      [...this.entries.values()].map((e) => ({
        peerId: e.peerId,
        isInitiator: e.isInitiator,
        peerRole: e.peerRole,
        connectionState: e.pc.connectionState,
      })),
    );
  }
}

// Обмеження відео до VP8 (+ rtx)
function preferVp8(pc: RTCPeerConnection): void {
  const capabilities = RTCRtpReceiver.getCapabilities('video');
  if (!capabilities) {
    return;
  }

  const codecs = capabilities.codecs.filter((c) => c.mimeType === 'video/VP8' || c.mimeType === 'video/rtx');

  for (const transceiver of pc.getTransceivers()) {
    if (transceiver.currentDirection !== 'stopped' && transceiver.receiver.track.kind === 'video') {
      try {
        transceiver.setCodecPreferences(codecs);
      } catch (err) {
        console.warn('setCodecPreferences failed', err);
      }
    }
  }
}

// Рядок o= (id і версія сесії): однаковий у повторах одного offer, новий — у кожному createOffer
function sessionOrigin(sdp: string | undefined): string | undefined {
  return sdp?.match(/^o=.*$/m)?.[0];
}

export function short(id: string): string {
  return id.substring(0, 8);
}
