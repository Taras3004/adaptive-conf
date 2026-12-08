import { inject, Injectable } from '@angular/core';
import { BackendHubClient } from './backend-hub-client';
import { ControlChannel } from './control-channel';
// Debug (було): import { waitForIceGathering, waitForOpen } from './ice';
import { logRemoteCandidates, traceIce, waitForIceGathering, waitForOpen } from './ice';

export type ExchangeType = 'offer' | 'answer';

// Вміст рядка обміну (docs/architecture.md, «Рядок обміну»)
export interface ExchangePayload {
  v: 1;
  type: ExchangeType;
  inviteId: string; // answer посилається на свій offer
  roomCode: string;
  participantId: string;
  displayName: string;
  sdp: string;
}

export interface InviteInfo {
  roomCode: string;
  inviterId: string;
  inviterName: string;
}

export class BootstrapError extends Error {}

const Prefix = 'ACONF1.';
const AcceptOpenTimeoutMs = 20_000;
// Гість перезапускає перевірки після кожного failed (~15 с у Chrome), поки чекає на вставку answer: ~10 хв
const MaxGuestRechecks = 40;

interface PendingInvite {
  pc: RTCPeerConnection;
  channel: RTCDataChannel;
  roomCode: string;
}

interface PendingGuest {
  pc: RTCPeerConnection;
  channel: Promise<RTCDataChannel>;
  invite: InviteInfo;
}

// Ручне рукостискання нового учасника: учасник кімнати створює рядок offer (запрошення), гість вставляє його
// і повертає рядок answer, учасник вставляє answer — DataChannel відкривається і переходить у ControlChannel.
// Рядок = `ACONF1.` + base64url(deflate-raw(JSON)), без шифрування: каналу передачі (месенджеру) довіряємо.
// Лише транспорт, не логіка кімнати: допуск робить Backend (JoinRequest до relay).
@Injectable({ providedIn: 'root' })
export class BootstrapService {
  private readonly hub = inject(BackendHubClient);
  private readonly control = inject(ControlChannel);

  // Рядок одноразовий
  private readonly used = new Set<string>();
  private readonly invites = new Map<string, PendingInvite>();
  private guest: PendingGuest | null = null;

  // ---------- Учасник кімнати: запрошення ----------

  // Offer з повним збором ICE (non-trickle). Можна мати кілька запрошень одночасно (inviteId).
  async createInvite(roomCode: string): Promise<string> {
    const self = this.requireSelf();

    const pc = new RTCPeerConnection({ iceServers: await this.hub.getIceServers() });
    traceIce(pc, 'invite'); // Debug
    const channel = pc.createDataChannel('control', { ordered: true }); // до createOffer
    const inviteId = crypto.randomUUID();
    this.invites.set(inviteId, { pc, channel, roomCode });

    await pc.setLocalDescription(await pc.createOffer());
    await waitForIceGathering(pc);

    return this.seal({
      v: 1,
      type: 'offer',
      inviteId,
      roomCode,
      participantId: self,
      displayName: this.hub.node()?.displayName ?? '',
      sdp: pc.localDescription?.sdp ?? '',
    });
  }

  // Вставлений answer = рішення учасника допустити гостя. Повертає, хто це.
  async acceptAnswer(text: string): Promise<{ participantId: string; displayName: string }> {
    const answer = await this.open(text, 'answer');
    const invite = this.invites.get(answer.inviteId);
    if (!invite || invite.roomCode !== answer.roomCode) {
      throw new BootstrapError('Запрошення для цього answer не знайдено (чуже або вже використане)');
    }

    this.invites.delete(answer.inviteId);
    logRemoteCandidates(answer.sdp, 'invite'); // Debug
    console.log(`[ice invite] answer pasted at ${new Date().toISOString()}`); // Debug
    await invite.pc.setRemoteDescription({ type: 'answer', sdp: answer.sdp });
    // Debug (було): await waitForOpen(invite.channel, AcceptOpenTimeoutMs);
    await waitForOpen(invite.channel, AcceptOpenTimeoutMs, invite.pc, 'invite');
    this.control.adopt(answer.participantId, invite.pc, invite.channel);

    return { participantId: answer.participantId, displayName: answer.displayName };
  }

  // ---------- Гість ----------

  // Вставлений offer → answer (передати назад тому, хто запросив)
  async answerInvite(text: string, displayName: string): Promise<{ answer: string; invite: InviteInfo }> {
    const self = this.requireSelf();
    const offer = await this.open(text, 'offer');
    this.cancelGuest();

    const pc = new RTCPeerConnection({ iceServers: await this.hub.getIceServers() });
    traceIce(pc, 'guest'); // Debug
    logRemoteCandidates(offer.sdp, 'guest'); // Debug
    const channel = new Promise<RTCDataChannel>((resolve) => (pc.ondatachannel = (event) => resolve(event.channel)));
    const invite: InviteInfo = { roomCode: offer.roomCode, inviterId: offer.participantId, inviterName: offer.displayName };
    this.guest = { pc, channel, invite };

    await pc.setRemoteDescription({ type: 'offer', sdp: offer.sdp });
    await pc.setLocalDescription(await pc.createAnswer());
    this.keepChecking(pc, offer.sdp);
    await waitForIceGathering(pc);

    const answer = await this.seal({
      v: 1,
      type: 'answer',
      inviteId: offer.inviteId,
      roomCode: offer.roomCode,
      participantId: self,
      displayName,
      sdp: pc.localDescription?.sdp ?? '',
    });
    console.log(`[ice guest] answer created at ${new Date().toISOString()}; send it back quickly`); // Debug
    return { answer, invite };
  }

  // Чекати, поки той, хто запросив, вставить answer і DataChannel відкриється; зв'язок переходить у ControlChannel
  async waitForLink(): Promise<InviteInfo> {
    const guest = this.guest;
    if (!guest) {
      throw new BootstrapError('Спершу вставте offer');
    }

    const channel = await guest.channel;
    // Debug (було): await waitForOpen(channel, AcceptOpenTimeoutMs);
    await waitForOpen(channel, AcceptOpenTimeoutMs, guest.pc, 'guest');

    this.guest = null;
    this.control.adopt(guest.invite.inviterId, guest.pc, channel);
    return guest.invite;
  }

  // Між різними мережами (NAT, що фільтрує вхідні пакети) пакети того, хто запросив, пройдуть до гостя лише через
  // «отвір», який NAT гостя відкрив власними перевірками. Chrome припиняє перевірки через ~15 с (failed), а answer
  // повертається месенджером довше — отвір закривається. Тому, поки гість чекає, після кожного failed кандидати
  // того, хто запросив, додаються знову з новим foundation: Chrome сприймає їх як нові і знову шле перевірки.
  // Коли answer вставлено, з'єднання встановлюється і зі стану failed.
  private keepChecking(pc: RTCPeerConnection, offerSdp: string): void {
    const candidates = offerSdp
      .split(/\r?\n/)
      .filter((line) => line.startsWith('a=candidate:'))
      .map((line) => line.substring('a='.length));
    let round = 0;

    pc.addEventListener('connectionstatechange', () => {
      if (pc.connectionState !== 'failed' || this.guest?.pc !== pc || round >= MaxGuestRechecks) {
        return;
      }

      round++;
      console.log(`[ice guest] re-adding inviter candidates, round ${round}`); // Debug
      for (const candidate of candidates) {
        const renewed = candidate.replace(/^candidate:(\S+)/, (_, foundation: string) => `candidate:${foundation}r${round}`);
        pc.addIceCandidate({ candidate: renewed, sdpMLineIndex: 0 }).catch((err: unknown) =>
          console.warn('[ice guest] re-adding candidate failed', err),
        );
      }
    });
  }

  cancelGuest(): void {
    this.guest?.pc.close();
    this.guest = null;
  }

  // ---------- Формат рядка ----------

  async seal(payload: ExchangePayload): Promise<string> {
    const compressed = await transform(new TextEncoder().encode(JSON.stringify(payload)), new CompressionStream('deflate-raw'));
    return Prefix + toBase64Url(compressed);
  }

  // Розбір і перевірки при прийомі; успішно прийнятий рядок позначається використаним
  async open(text: string, expectedType: ExchangeType): Promise<ExchangePayload> {
    const trimmed = text.trim();
    if (!trimmed.startsWith(Prefix)) {
      throw new BootstrapError('Це не рядок AdaptiveConf (немає префікса ACONF1.)');
    }

    let payload: ExchangePayload;
    try {
      const plain = await transform(fromBase64Url(trimmed.substring(Prefix.length)), new DecompressionStream('deflate-raw'));
      payload = JSON.parse(new TextDecoder().decode(plain)) as ExchangePayload;
    } catch (err) {
      throw new BootstrapError('Рядок пошкоджено або обрізано', { cause: err });
    }

    if (payload.v !== 1 || typeof payload.sdp !== 'string' || !payload.inviteId || !payload.participantId || !payload.roomCode) {
      throw new BootstrapError('Неочікуваний вміст рядка');
    }
    if (payload.type !== expectedType) {
      throw new BootstrapError(expectedType === 'offer' ? 'Це answer, а потрібен offer' : 'Це offer, а потрібен answer');
    }

    const key = `${payload.type}:${payload.inviteId}`;
    if (this.used.has(key)) {
      throw new BootstrapError('Рядок уже використано');
    }
    this.used.add(key);

    return payload;
  }

  // ---------- Внутрішнє ----------

  private requireSelf(): string {
    const self = this.hub.node()?.participantId;
    if (!self) {
      throw new BootstrapError('Немає з’єднання з бекендом');
    }
    return self;
  }
}

// ---------- Кодування ----------

async function transform(input: Uint8Array, stream: CompressionStream | DecompressionStream): Promise<Uint8Array<ArrayBuffer>> {
  const body = new Response(input as Uint8Array<ArrayBuffer>).body;
  if (!body) {
    throw new Error('Empty stream');
  }
  return new Uint8Array(await new Response(body.pipeThrough(stream)).arrayBuffer());
}

export function toBase64Url(bytes: Uint8Array): string {
  let binary = '';
  bytes.forEach((b) => (binary += String.fromCharCode(b)));
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

export function fromBase64Url(text: string): Uint8Array<ArrayBuffer> {
  if (!/^[A-Za-z0-9_-]*$/.test(text)) {
    throw new Error('Invalid base64url');
  }
  const base64 = text.replace(/-/g, '+').replace(/_/g, '/') + '==='.slice((text.length + 3) % 4);
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}
