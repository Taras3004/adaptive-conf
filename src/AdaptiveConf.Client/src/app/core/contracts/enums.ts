// Дзеркала enum-ів AdaptiveConf.Application.Enums. Сервер серіалізує enum-и рядками (JsonStringEnumConverter).
export type CandidateType = 'Unknown' | 'Host' | 'Srflx' | 'Prflx' | 'Relay';
export type HostEligibility = 'Unknown' | 'NotEligible' | 'Eligible';
export type JoinFailure = 'RoomNotFound' | 'RejectedByHost' | 'RoomFull' | 'NoRelay' | 'NoResponse';
export type NodeRole = 'Participant' | 'Relay';
export type ParticipantStatus = 'Active' | 'Lost';
export type QualityLimitationReason = 'None' | 'Cpu' | 'Bandwidth' | 'Other';
export type RoomStatus = 'Active' | 'NoRelay' | 'Closed';
export type SignalKind = 'Offer' | 'Answer' | 'IceCandidate';
export type TopologyMode = 'FullMesh' | 'Relay';
export type LinkState = 'Open' | 'Closed' | 'Failed';
export type PeerMessageType =
  | 'Heartbeat'
  | 'Metrics'
  | 'RoomState'
  | 'JoinRequest'
  | 'JoinResult'
  | 'ParticipantLeft'
  | 'MediaSignal'
  | 'ControlSignal';
