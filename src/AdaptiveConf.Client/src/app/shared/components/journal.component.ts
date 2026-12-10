import { Component, inject, signal } from '@angular/core';
import { AuditEntry, SessionRecord } from '../../core/contracts/audit';
import { BackendHubClient } from '../../core/services/backend-hub-client';
import { short } from '../../core/services/peer-manager';

// Локальний журнал вузла (SQLite): список сесій і події вибраної сесії
@Component({
  selector: 'journal-component',
  template: `
    <details (toggle)="onToggle($event)">
      <summary>Journal (sessions)</summary>
      <button [disabled]="loading()" (click)="load()">Refresh</button>
      @if (error(); as e) {
        <p class="error">{{ e }}</p>
      }
      <table>
        <tr>
          <th>#</th><th>Room</th><th>Mode</th><th>Started</th><th>Duration</th><th>Ended</th>
          <th>Max participants</th><th>Sent, MB</th><th>Received, MB</th>
        </tr>
        @for (s of sessions(); track s.id) {
          <tr class="clickable" [class.selected]="s.id === selected()" (click)="select(s.id)">
            <td>{{ s.id }}</td>
            <td>{{ s.roomCode }}</td>
            <td>{{ s.mode }}</td>
            <td>{{ time(s.startedAt) }}</td>
            <td>{{ duration(s) }}</td>
            <td>{{ s.endedAt ? 'left' : 'interrupted / now' }}</td>
            <td>{{ s.maxParticipants }}</td>
            <td>{{ mb(s.bytesSent) }}</td>
            <td>{{ mb(s.bytesReceived) }}</td>
          </tr>
        } @empty {
          <tr><td colspan="9" class="muted">No sessions yet</td></tr>
        }
      </table>

      @if (selected() !== null) {
        <h4>Events of session #{{ selected() }}</h4>
        <table>
          <tr><th>Time</th><th>Epoch</th><th>Event</th><th>Participant</th><th>Details</th></tr>
          @for (e of events(); track $index) {
            <tr>
              <td>{{ time(e.at) }}</td>
              <td>{{ e.epoch }}</td>
              <td>{{ e.event }}</td>
              <td>{{ e.participantId ? short(e.participantId) : '' }}</td>
              <td>{{ e.details }}</td>
            </tr>
          }
        </table>
      }
    </details>
  `,
})
export class JournalComponent {
  private readonly hub = inject(BackendHubClient);

  readonly sessions = signal<SessionRecord[]>([]);
  readonly events = signal<AuditEntry[]>([]);
  readonly selected = signal<number | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly short = short;

  onToggle(event: Event): void {
    if ((event.target as HTMLDetailsElement).open) {
      this.load().catch((err: unknown) => this.error.set(String(err)));
    }
  }

  async load(): Promise<void> {
    await this.run(async () => this.sessions.set(await this.hub.getSessions()));
  }

  select(id: number): void {
    this.selected.set(id);
    this.run(async () => this.events.set(await this.hub.getSessionEvents(id))).catch((err: unknown) =>
      this.error.set(String(err)),
    );
  }

  time(iso: string): string {
    return new Date(iso).toLocaleString();
  }

  duration(s: SessionRecord): string {
    const ms = new Date(s.endedAt ?? s.lastSeenAt).getTime() - new Date(s.startedAt).getTime();
    const total = Math.max(0, Math.round(ms / 1000));
    return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
  }

  mb(bytes: number): string {
    return (bytes / 1_000_000).toFixed(1);
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      await action();
    } catch (err) {
      this.error.set(err instanceof Error ? err.message : String(err));
    } finally {
      this.loading.set(false);
    }
  }
}
