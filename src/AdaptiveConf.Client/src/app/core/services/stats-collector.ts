import { inject, Injectable } from '@angular/core';
import { CandidateType, QualityLimitationReason } from '../contracts/enums';
import { LinkStats } from '../contracts/metrics-report';
import { BackendHubClient } from './backend-hub-client';
import { PeerManager } from './peer-manager';
import { RoomStateService } from './room-state.service';

const IntervalMs = 1000;
const EmptyGuid = '00000000-0000-0000-0000-000000000000';

// Поля RTCStats, які нас цікавлять (лише Chromium має availableOutgoingBitrate і qualityLimitationReason)
interface RtcStat {
  id: string;
  type: string;
  kind?: string;
  state?: string;
  nominated?: boolean;
  selectedCandidatePairId?: string;
  localCandidateId?: string;
  remoteCandidateId?: string;
  candidateType?: string;
  currentRoundTripTime?: number;
  availableOutgoingBitrate?: number;
  jitter?: number;
  fractionLost?: number;
  bytesSent?: number;
  bytesReceived?: number;
  qualityLimitationReason?: string;
  totalEncodeTime?: number;
  framesEncoded?: number;
}

interface Previous {
  at: number;
  bytesSent: number;
  bytesReceived: number;
}

// Раз на секунду getStats() кожного з'єднання → MetricsReport → бекенд
@Injectable({ providedIn: 'root' })
export class StatsCollector {
  private readonly hub = inject(BackendHubClient);
  private readonly peers = inject(PeerManager);
  private readonly roomState = inject(RoomStateService);

  private readonly previous = new Map<string, Previous>();
  private running = false;

  constructor() {
    setInterval(() => {
      this.collect().catch((err: unknown) => console.error('Stats collection failed', err));
    }, IntervalMs);
  }

  private async collect(): Promise<void> {
    const connections = this.peers.connections();
    if (this.running || !this.hub.isConnected || !this.roomState.inRoom() || connections.length === 0) {
      return;
    }

    this.running = true;
    try {
      const links: LinkStats[] = [];
      for (const { peerId, pc } of connections) {
        if (pc.connectionState === 'connected') {
          links.push(this.toLinkStats(peerId, await pc.getStats()));
        }
      }

      const alive = new Set(connections.map((c) => c.peerId));
      [...this.previous.keys()].filter((id) => !alive.has(id)).forEach((id) => this.previous.delete(id));

      if (links.length > 0) {
        await this.hub.reportMetrics({ participantId: EmptyGuid, measuredAt: new Date().toISOString(), links });
      }
    } finally {
      this.running = false;
    }
  }

  private toLinkStats(peerId: string, report: RTCStatsReport): LinkStats {
    const stats = [...report.values()] as RtcStat[];
    const byId = new Map(stats.map((s) => [s.id, s]));

    const transport = stats.find((s) => s.type === 'transport' && s.selectedCandidatePairId);
    const pair =
      (transport?.selectedCandidatePairId ? byId.get(transport.selectedCandidatePairId) : undefined) ??
      stats.find((s) => s.type === 'candidate-pair' && s.nominated && s.state === 'succeeded');
    const local = pair?.localCandidateId ? byId.get(pair.localCandidateId) : undefined;
    const remote = pair?.remoteCandidateId ? byId.get(pair.remoteCandidateId) : undefined;

    const outbound = stats.filter((s) => s.type === 'outbound-rtp');
    const inbound = stats.filter((s) => s.type === 'inbound-rtp');
    const outboundVideo = outbound.filter((s) => s.kind === 'video');
    const inboundVideo = inbound.filter((s) => s.kind === 'video');
    const remoteInbound = stats.filter((s) => s.type === 'remote-inbound-rtp');

    const now = performance.now();
    const bytesSent = sum(outbound.map((s) => s.bytesSent));
    const bytesReceived = sum(inbound.map((s) => s.bytesReceived));
    const prev = this.previous.get(peerId);
    this.previous.set(peerId, { at: now, bytesSent, bytesReceived });
    const seconds = prev ? (now - prev.at) / 1000 : 0;

    const framesEncoded = sum(outboundVideo.map((s) => s.framesEncoded));
    const encodeTime = sum(outboundVideo.map((s) => s.totalEncodeTime));

    return {
      peerId,
      localCandidateType: candidateType(local?.candidateType),
      remoteCandidateType: candidateType(remote?.candidateType),
      rttMs: pair?.currentRoundTripTime !== undefined ? pair.currentRoundTripTime * 1000 : null,
      inboundJitterMs: maxOrNull(inboundVideo.map((s) => s.jitter), 1000),
      remoteJitterMs: maxOrNull(remoteInbound.map((s) => s.jitter), 1000),
      fractionLost: maxOrNull(remoteInbound.map((s) => s.fractionLost), 1),
      outboundKbps: prev && seconds > 0 ? ((bytesSent - prev.bytesSent) * 8) / 1000 / seconds : null,
      inboundKbps: prev && seconds > 0 ? ((bytesReceived - prev.bytesReceived) * 8) / 1000 / seconds : null,
      availableOutgoingKbps:
        pair?.availableOutgoingBitrate !== undefined ? pair.availableOutgoingBitrate / 1000 : null,
      encodeMsPerFrame: framesEncoded > 0 ? (encodeTime / framesEncoded) * 1000 : null,
      limitation: limitation(outboundVideo.map((s) => s.qualityLimitationReason)),
    };
  }
}

function sum(values: (number | undefined)[]): number {
  return values.reduce<number>((acc, v) => acc + (v ?? 0), 0);
}

function maxOrNull(values: (number | undefined)[], scale: number): number | null {
  const defined = values.filter((v): v is number => v !== undefined);
  return defined.length > 0 ? Math.max(...defined) * scale : null;
}

function candidateType(type: string | undefined): CandidateType {
  switch (type) {
    case 'host':
      return 'Host';
    case 'srflx':
      return 'Srflx';
    case 'prflx':
      return 'Prflx';
    case 'relay':
      return 'Relay';
    default:
      return 'Unknown';
  }
}

// Найгірша причина серед вихідних відеопотоків: cpu > bandwidth > other > none
function limitation(reasons: (string | undefined)[]): QualityLimitationReason {
  if (reasons.includes('cpu')) {
    return 'Cpu';
  }
  if (reasons.includes('bandwidth')) {
    return 'Bandwidth';
  }
  if (reasons.includes('other')) {
    return 'Other';
  }
  return 'None';
}
