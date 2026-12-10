import { Component, computed, inject, OnInit, signal } from '@angular/core';
import { TopologyMode } from '../../core/contracts/enums';
import { BackendHubClient } from '../../core/services/backend-hub-client';
import { BootstrapService } from '../../core/services/bootstrap.service';
import { LocalMediaService } from '../../core/services/local-media.service';
import { PeerManager, short } from '../../core/services/peer-manager';
import { RoomStateService } from '../../core/services/room-state.service';
import { JournalComponent } from './journal.component';

// Мінімальний UI: лише функціонал, без дизайну (прості глобальні стилі в styles.css).
// Вхід: учасник кімнати створює offer (запрошення) → гість вставляє його і повертає answer → учасник вставляє answer.
@Component({
  templateUrl: 'conference.component.html',
  selector: 'conference-component',
  imports: [JournalComponent],
})
export class ConferenceComponent implements OnInit {
  readonly hub = inject(BackendHubClient);
  readonly roomState = inject(RoomStateService);
  readonly peers = inject(PeerManager);
  readonly localMedia = inject(LocalMediaService);
  private readonly bootstrap = inject(BootstrapService);

  readonly error = signal<string | null>(null);
  readonly busy = signal(false);
  readonly short = short;

  // Гість: answer для передачі назад і стан очікування
  readonly answerText = signal<string | null>(null);
  readonly guestStatus = signal<string | null>(null);

  // Учасник кімнати: запрошення і результат прийняття
  readonly inviteText = signal<string | null>(null);
  readonly accepted = signal<string | null>(null);
  private readonly acceptedGuestId = signal<string | null>(null);

  // «… connected, joining» ховається, щойно гість з'явився в кімнаті
  readonly acceptedText = computed(() => {
    const guest = this.acceptedGuestId();
    const joined = guest !== null && (this.roomState.room()?.participants.some((p) => p.id === guest) ?? false);
    return joined ? null : this.accepted();
  });

  readonly participants = computed(() => {
    const room = this.roomState.room();
    const peers = this.peers.peers();
    const links = this.roomState.controlLinks();
    const self = this.hub.node()?.participantId;

    return (room?.participants ?? []).map((p) => ({
      ...p,
      isSelf: p.id === self,
      isRelay: p.id === room?.relayId,
      successorIndex: room?.successors.indexOf(p.id) ?? -1,
      connection: peers.find((c) => c.peerId === p.id),
      control: links[p.id] ?? '',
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

  // ---------- Учасник кімнати ----------

  async invite(): Promise<void> {
    await this.run(async () => {
      const room = this.roomState.room();
      if (!room) {
        throw new Error('Not in a room');
      }
      this.accepted.set(null);
      this.inviteText.set(await this.bootstrap.createInvite(room.roomCode));
    });
  }

  async acceptAnswer(answer: string): Promise<void> {
    await this.run(async () => {
      const guest = await this.bootstrap.acceptAnswer(answer);
      this.inviteText.set(null);
      this.accepted.set(`${guest.displayName} (${short(guest.participantId)}) connected, joining…`);
      this.acceptedGuestId.set(guest.participantId);
    });
  }

  // ---------- Гість ----------

  // Вставлений offer → answer; далі у фоні: чекати відкриття зв'язку і увійти через того, хто запросив
  async answer(offer: string, displayName: string, synthetic: boolean): Promise<void> {
    await this.run(async () => {
      await this.prepareMedia(displayName, synthetic);
      const { answer, invite } = await this.bootstrap.answerInvite(offer, displayName);
      this.answerText.set(answer);
      this.guestStatus.set(`Send the answer to ${invite.inviterName}; waiting for them to paste it…`);

      this.joinWhenLinked(displayName).catch((err: unknown) => {
        console.error(err);
        this.guestStatus.set(null);
        this.error.set(err instanceof Error ? err.message : String(err));
      });
    });
  }

  private async joinWhenLinked(displayName: string): Promise<void> {
    const invite = await this.bootstrap.waitForLink();
    this.guestStatus.set(`Connected to ${invite.inviterName}, joining room ${invite.roomCode}…`);

    const result = await this.hub.joinRoom({ roomCode: invite.roomCode, displayName, viaParticipantId: invite.inviterId });
    if (!result.success) {
      throw new Error(`Join failed: ${result.failure}`);
    }

    this.answerText.set(null);
    this.guestStatus.set(null);
  }

  async leave(): Promise<void> {
    await this.run(async () => {
      await this.hub.leaveRoom(); // бекенд надішле Closed і команди роз'єднання
      await this.localMedia.stop();
      this.inviteText.set(null);
      this.accepted.set(null);
    });
  }

  copy(text: string): void {
    navigator.clipboard.writeText(text).catch((err: unknown) => this.error.set(`Copy failed: ${String(err)}`));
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
