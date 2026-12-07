import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { TopologyMode } from '../../core/contracts/enums';
import { BackendHubClient } from '../../core/services/backend-hub-client';
import { LocalMediaService } from '../../core/services/local-media.service';
import { PeerManager, short } from '../../core/services/peer-manager';
import { RoomStateService } from '../../core/services/room-state.service';

// Мінімальний UI для тестування: лише функціонал
@Component({
  templateUrl: 'conference.component.html',
  selector: 'conference-component',
})
export class ConferenceComponent implements OnInit {
  readonly hub = inject(BackendHubClient);
  readonly roomState = inject(RoomStateService);
  readonly peers = inject(PeerManager);
  readonly localMedia = inject(LocalMediaService);

  readonly error = signal<string | null>(null);
  readonly busy = signal(false);
  readonly short = short;

  readonly participants = computed(() => {
    const room = this.roomState.room();
    const peers = this.peers.peers();
    const self = this.hub.node()?.participantId;

    return (room?.participants ?? []).map((p) => ({
      ...p,
      isSelf: p.id === self,
      isRelay: p.id === room?.relayId,
      successorIndex: room?.successors.indexOf(p.id) ?? -1,
      connection: peers.find((c) => c.peerId === p.id),
    }));
  });

  readonly remoteVideos = computed(() => {
    const room = this.roomState.room();
    return this.peers.remoteStreams().map((r) => ({
      ...r,
      name: room?.participants.find((p) => p.id === r.participantId)?.displayName ?? short(r.participantId),
    }));
  });

  ngOnInit(): void {
    this.hub.start().catch((err: unknown) => this.error.set(`Hub start failed: ${String(err)}`));
  }

  async create(displayName: string, mode: string, synthetic: boolean): Promise<void> {
    await this.run(async () => {
      await this.prepareMedia(displayName, synthetic);
      await this.hub.createRoom({ displayName, mode: mode as TopologyMode });
    });
  }

  async join(invite: string, displayName: string, synthetic: boolean): Promise<void> {
    await this.run(async () => {
      // Запрошення: http://localhost:5150/?room=K7P2QX
      const url = new URL(invite.trim());
      const roomCode = url.searchParams.get('room');
      if (!roomCode) {
        throw new Error('Invite has no ?room= parameter');
      }

      await this.prepareMedia(displayName, synthetic);
      const result = await this.hub.joinRoom({ entryPoint: url.origin, roomCode, token: null, displayName });
      if (!result.success) {
        throw new Error(`Join failed: ${result.failure}`);
      }
    });
  }

  async leave(): Promise<void> {
    await this.run(async () => {
      await this.hub.leaveRoom(); // бекенд надішле Closed і команди роз'єднання
      await this.localMedia.stop();
    });
  }

  private async prepareMedia(displayName: string, synthetic: boolean): Promise<void> {
    this.localMedia.label = displayName;
    this.localMedia.synthetic = synthetic;
    await this.localMedia.getStream(); // запит камери до того, як прийдуть команди з'єднання
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (err) {
      console.error(err);
      this.error.set(err instanceof Error ? err.message : String(err));
    } finally {
      this.busy.set(false);
    }
  }
}
