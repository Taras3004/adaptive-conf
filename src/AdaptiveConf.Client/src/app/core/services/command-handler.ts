import { inject, Injectable } from '@angular/core';
import { BackendCommand, BackendHubClient } from './backend-hub-client';
import { PeerManager, short } from './peer-manager';
import { RoomStateService } from './room-state.service';

// Відкидає команди з епохою, нижчою за найбільшу побачену; решту виконує по черзі:
// з'єднання й ролі → PeerManager, стан кімнати → RoomStateService.
@Injectable({ providedIn: 'root' })
export class CommandHandler {
  private readonly hub = inject(BackendHubClient);
  private readonly peers = inject(PeerManager);
  private readonly roomState = inject(RoomStateService);

  private roomCode: string | null = null;
  private epoch = 0;
  private queue: Promise<void> = Promise.resolve();

  constructor() {
    this.hub.commands.subscribe((command) => {
      this.queue = this.queue
        .then(() => this.handle(command))
        .catch((err: unknown) => {
          console.error('Command failed', command, err);
          this.roomState.log(`ERROR ${command.type}: ${err instanceof Error ? err.message : String(err)}`);
        });
    });
  }

  private async handle(command: BackendCommand): Promise<void> {
    if (command.type === 'roomState') {
      const state = command.state;

      // Нова кімната (напр. бекенд перезапущено) — епохи рахуються заново
      if (state.roomCode !== this.roomCode) {
        this.roomCode = state.roomCode;
        this.epoch = 0;
      }
      if (!this.accept(state.epoch, 'RoomState')) {
        return;
      }

      this.roomState.setRoom(state);
      this.roomState.log(`state epoch=${state.epoch} status=${state.status} relay=${state.relayId ? short(state.relayId) : '-'}`);
      return;
    }

    const { epoch } = command.command;
    if (!this.accept(epoch, command.type)) {
      return;
    }

    switch (command.type) {
      case 'connect':
        this.roomState.log(
          `connect ${short(command.command.peerId)} initiator=${command.command.isInitiator} peerRole=${command.command.peerRole}`,
        );
        await this.peers.connect(command.command);
        break;
      case 'disconnect':
        this.roomState.log(`disconnect ${short(command.command.peerId)}`);
        await this.peers.disconnect(command.command.peerId);
        break;
      case 'setRole':
        this.roomState.log(`role ${command.command.role}`);
        this.roomState.setRole(command.command.role);
        await this.peers.setRole(command.command.role);
        break;
    }
  }

  private accept(epoch: number, what: string): boolean {
    if (epoch < this.epoch) {
      this.roomState.log(`drop stale ${what} (epoch ${epoch} < ${this.epoch})`);
      return false;
    }

    this.epoch = epoch;
    return true;
  }
}
