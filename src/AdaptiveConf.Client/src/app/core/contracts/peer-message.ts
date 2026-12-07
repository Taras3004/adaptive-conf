import { PeerMessageType } from './enums';

// Єдиний конверт між вузлами (AdaptiveConf.Application.Contracts.PeerMessage).
// ControlChannel не розбирає payload (крім власних ControlSignal).
export interface PeerMessage {
  id: string;
  from: string;
  to: string | null; // null = усім прямим зв'язкам, без пересилання
  type: PeerMessageType;
  epoch: number | null;
  ttl: number;
  payload: string; // JSON
}

export const InitialTtl = 2;
