import { computed, Injectable, signal } from '@angular/core';
import { NodeRole } from '../contracts/enums';
import { RoomState } from '../contracts/room-state';

const MaxEvents = 50;

// Стан кімнати для UI. Пише CommandHandler (стан, роль) і ControlChannel (стан зв'язків); читає ConferenceComponent.
@Injectable({ providedIn: 'root' })
export class RoomStateService {
  readonly room = signal<RoomState | null>(null);
  readonly role = signal<NodeRole>('Participant');
  readonly events = signal<string[]>([]);

  readonly epoch = computed(() => this.room()?.epoch ?? 0);
  readonly inRoom = computed(() => {
    const room = this.room();
    return room !== null && room.status !== 'Closed';
  });

  readonly relay = computed(() => {
    const room = this.room();
    return room?.participants.find((p) => p.id === room.relayId) ?? null;
  });

  // Стан control-зв'язків (ControlChannel): peerId → 'open' | 'connecting'
  readonly controlLinks = signal<Record<string, string>>({});

  readonly recovering = computed(() => {
    const room = this.room();
    return room !== null && (room.status === 'NoRelay' || room.participants.some((p) => p.status === 'Lost'));
  });

  setRoom(state: RoomState): void {
    this.room.set(state);
  }

  setControlLinks(links: Record<string, string>): void {
    this.controlLinks.set(links);
  }

  setRole(role: NodeRole): void {
    this.role.set(role);
  }

  log(message: string): void {
    const line = `${new Date().toISOString().substring(11, 23)} ${message}`;
    console.log(line);
    this.events.update((events) => [line, ...events].slice(0, MaxEvents));
  }
}
