import { NodeRole } from './enums';

export interface ConnectToPeerCommand {
  peerId: string;
  isInitiator: boolean; // хто створює offer
  peerRole: NodeRole;
  epoch: number;
}

export interface DisconnectFromPeerCommand {
  peerId: string;
  epoch: number;
}

export interface SetRoleCommand {
  role: NodeRole;
  epoch: number;
}
