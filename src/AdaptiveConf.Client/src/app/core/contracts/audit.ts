import { TopologyMode } from './enums';

// Дзеркала AdaptiveConf.Application.Entities.SessionRecord / AuditEntry (локальний журнал SQLite)
export interface SessionRecord {
  id: number;
  roomCode: string;
  mode: TopologyMode;
  startedAt: string;
  lastSeenAt: string;
  endedAt: string | null; // null — застосунок закрито без виходу з кімнати
  maxParticipants: number;
  bytesSent: number;
  bytesReceived: number;
}

export interface AuditEntry {
  at: string;
  roomCode: string;
  epoch: number;
  event: string;
  participantId: string | null;
  details: string | null;
}

// AdaptiveConf.Application.Contracts.FailoverReport (вимірювання для експериментів)
export interface FailoverReport {
  epoch: number;
  oldRelayId: string | null;
  newRelayId: string | null;
  planned: boolean;
  stateAppliedAt: string;
  firstFrameAt: string | null;
}
