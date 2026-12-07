import { SignalKind } from './enums';

export interface SignalEnvelope {
  fromParticipantId: string; // бекенд підставляє свій ParticipantId сам
  toParticipantId: string;
  kind: SignalKind;
  payload: string; // бекенд не розбирає; формат — див. PeerManager
  epoch: number;
}
