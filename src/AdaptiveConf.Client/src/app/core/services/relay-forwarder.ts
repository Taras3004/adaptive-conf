import { Injectable } from '@angular/core';

// Вихідні з'єднання, у які RelayForwarder додає треки. Реалізує PeerManager і передає себе через attach(),
// щоб не було циклічної DI-залежності PeerManager ↔ RelayForwarder.
export interface ForwardingTargets {
  peerIds(): string[];
  addTrack(peerId: string, track: MediaStreamTrack, stream: MediaStream): RTCRtpSender | null;
  removeSender(peerId: string, sender: RTCRtpSender): void;
}

interface IncomingTrack {
  track: MediaStreamTrack;
  stream: MediaStream;
}

// У ролі relay пересилає вхідні треки кожного учасника в з'єднання з усіма іншими.
@Injectable({ providedIn: 'root' })
export class RelayForwarder {
  private targets: ForwardingTargets | null = null;
  private enabled = false;

  // джерело → його треки
  private readonly incoming = new Map<string, IncomingTrack[]>();
  // `${джерело}|${ціль}` → sender-и пересланих треків
  private readonly senders = new Map<string, RTCRtpSender[]>();

  attach(targets: ForwardingTargets): void {
    this.targets = targets;
  }

  setEnabled(enabled: boolean): void {
    if (this.enabled === enabled) {
      return;
    }

    this.enabled = enabled;

    if (enabled) {
      for (const [source, tracks] of this.incoming) {
        for (const target of this.otherPeers(source)) {
          tracks.forEach((t) => this.forward(source, target, t));
        }
      }
    } else {
      for (const key of [...this.senders.keys()]) {
        this.removeSenders(key);
      }
    }
  }

  trackReceived(source: string, track: MediaStreamTrack, stream: MediaStream): void {
    const tracks = this.incoming.get(source) ?? [];
    if (tracks.some((t) => t.track.id === track.id)) {
      return;
    }

    const item = { track, stream };
    this.incoming.set(source, [...tracks, item]);

    if (this.enabled) {
      for (const target of this.otherPeers(source)) {
        this.forward(source, target, item);
      }
    }
  }

  // Нове з'єднання: переслати в нього все, що вже приходить від інших
  peerAdded(target: string): void {
    if (!this.enabled) {
      return;
    }

    for (const [source, tracks] of this.incoming) {
      if (source !== target) {
        tracks.forEach((t) => this.forward(source, target, t));
      }
    }
  }

  // З'єднання закрите: його треки більше не пересилаються, sender-и в його бік зникли разом із ним
  peerRemoved(peer: string): void {
    this.incoming.delete(peer);

    for (const key of [...this.senders.keys()]) {
      const [source, target] = key.split('|');
      if (source === peer) {
        this.removeSenders(key);
      } else if (target === peer) {
        this.senders.delete(key);
      }
    }
  }

  // Чиї потоки переслано цілі: streamId → participantId (передається в offer, щоб учасник знав власника потоку)
  streamOwners(target: string): Record<string, string> {
    const owners: Record<string, string> = {};

    if (this.enabled) {
      for (const [source, tracks] of this.incoming) {
        if (source !== target) {
          tracks.forEach((t) => (owners[t.stream.id] = source));
        }
      }
    }

    return owners;
  }

  private forward(source: string, target: string, item: IncomingTrack): void {
    const sender = this.targets?.addTrack(target, item.track, item.stream);
    if (sender) {
      const key = `${source}|${target}`;
      this.senders.set(key, [...(this.senders.get(key) ?? []), sender]);
    }
  }

  private removeSenders(key: string): void {
    const target = key.split('|')[1];
    this.senders.get(key)?.forEach((s) => this.targets?.removeSender(target, s));
    this.senders.delete(key);
  }

  private otherPeers(source: string): string[] {
    return this.targets?.peerIds().filter((id) => id !== source) ?? [];
  }
}
