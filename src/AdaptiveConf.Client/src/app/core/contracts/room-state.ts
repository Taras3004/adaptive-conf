import { HostEligibility, ParticipantStatus, RoomStatus, TopologyMode } from './enums';

// Guid, Uri і DateTimeOffset приходять рядками
export interface NodeIdentity {
  participantId: string;
  displayName: string;
}

export interface Participant {
  id: string;
  displayName: string;
  eligibility: HostEligibility;
  status: ParticipantStatus;
  lostSince: string | null;
}

export interface RoomState {
  roomCode: string;
  epoch: number;
  mode: TopologyMode;
  status: RoomStatus;
  relayId: string | null; // null лише в стані NoRelay
  successors: string[];
  participants: Participant[]; // порядок входу; лише додається (пізніший створює offer control-зв'язку)
}
