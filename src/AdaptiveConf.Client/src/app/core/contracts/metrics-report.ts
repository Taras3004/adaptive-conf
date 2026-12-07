import { CandidateType, QualityLimitationReason } from './enums';

export interface LinkStats {
  peerId: string;
  localCandidateType: CandidateType;
  remoteCandidateType: CandidateType;
  rttMs: number | null;
  inboundJitterMs: number | null;
  remoteJitterMs: number | null;
  fractionLost: number | null; // 0..1
  outboundKbps: number | null;
  inboundKbps: number | null;
  availableOutgoingKbps: number | null;
  encodeMsPerFrame: number | null;
  limitation: QualityLimitationReason;
}

export interface MetricsReport {
  participantId: string; // бекенд підставляє свій ParticipantId сам
  measuredAt: string;
  links: LinkStats[];
}
