import { effect, inject, Injectable, untracked } from '@angular/core';
import { RoomState } from '../contracts/room-state';
import { BackendHubClient } from './backend-hub-client';
import { PeerManager, short } from './peer-manager';
import { RoomStateService } from './room-state.service';

const PollMs = 50;
const TimeoutMs = 20_000;

// Вимірювання для експериментів (без рішень про ролі): після зміни relay в режимі Relay чекає першого
// декодованого відеокадру через нове з'єднання і повідомляє бекенд (ReportFailover → консоль і CSV).
// Учасник чекає кадру від нового relay; сам новий relay — від будь-якого учасника.
@Injectable({ providedIn: 'root' })
export class FailoverProbe {
  private readonly hub = inject(BackendHubClient);
  private readonly peers = inject(PeerManager);
  private readonly roomState = inject(RoomStateService);

  private previous: RoomState | null = null;
  private generation = 0;

  constructor() {
    effect(() => {
      const room = this.roomState.room();
      untracked(() => this.onRoom(room));
    });
  }

  private onRoom(room: RoomState | null): void {
    const prev = this.previous;
    this.previous = room && room.status !== 'Closed' ? room : null;

    if (!this.previous) {
      this.generation++; // вихід з кімнати — поточне вимірювання скасовується
      this.roomState.mediaRecovering.set(false);
    }

    if (
      !prev ||
      !room ||
      room.mode !== 'Relay' ||
      room.roomCode !== prev.roomCode ||
      room.epoch <= prev.epoch ||
      room.relayId === prev.relayId ||
      !room.relayId
    ) {
      return;
    }

    const oldRelayId = prev.relayId;
    const planned = oldRelayId !== null && room.participants.find((p) => p.id === oldRelayId)?.status === 'Active';
    const generation = ++this.generation;
    this.roomState.mediaRecovering.set(true);

    this.measure(room, oldRelayId, planned, generation)
      .catch((err: unknown) => console.error('Failover measurement failed', err))
      .finally(() => {
        if (generation === this.generation) {
          this.roomState.mediaRecovering.set(false);
        }
      });
  }

  private async measure(room: RoomState, oldRelayId: string | null, planned: boolean, generation: number): Promise<void> {
    const stateAppliedAt = new Date();
    const newRelayId = room.relayId;
    const self = this.hub.node()?.participantId;
    const iAmRelay = newRelayId === self;
    const matches = (peerId: string): boolean => (iAmRelay ? true : peerId === newRelayId);

    // З'єднання, що вже існували, мають рахуватися від поточного числа кадрів
    const baseline = new Map<RTCPeerConnection, number>();
    for (const { peerId, pc } of this.peers.connections()) {
      if (matches(peerId)) {
        baseline.set(pc, await framesDecoded(pc));
      }
    }

    let firstFrameAt: Date | null = null;
    while (!firstFrameAt && Date.now() - stateAppliedAt.getTime() < TimeoutMs) {
      if (generation !== this.generation) {
        return; // нова зміна relay або вихід — це вимірювання вже не має сенсу
      }

      for (const { peerId, pc } of this.peers.connections()) {
        if (!matches(peerId) || pc.connectionState === 'closed') {
          continue;
        }
        if ((await framesDecoded(pc)) > (baseline.get(pc) ?? 0)) {
          firstFrameAt = new Date();
          break;
        }
      }

      if (!firstFrameAt) {
        await new Promise((resolve) => setTimeout(resolve, PollMs));
      }
    }

    const ms = firstFrameAt ? firstFrameAt.getTime() - stateAppliedAt.getTime() : null;
    this.roomState.log(
      `failover probe epoch=${room.epoch} ${planned ? 'planned' : 'failover'} ${short(oldRelayId ?? '')}→${short(newRelayId ?? '')}: ` +
        (ms === null ? 'no frame within 20 s' : `first frame +${ms} ms after state`),
    );

    await this.hub.reportFailover({
      epoch: room.epoch,
      oldRelayId,
      newRelayId,
      planned,
      stateAppliedAt: stateAppliedAt.toISOString(),
      firstFrameAt: firstFrameAt?.toISOString() ?? null,
    });
  }
}

async function framesDecoded(pc: RTCPeerConnection): Promise<number> {
  const report = await pc.getStats();
  let frames = 0;
  report.forEach((s: { type: string; kind?: string; framesDecoded?: number }) => {
    if (s.type === 'inbound-rtp' && s.kind === 'video') {
      frames += s.framesDecoded ?? 0;
    }
  });
  return frames;
}
