import { JoinFailure, LinkState, TopologyMode } from './enums';
import { RoomState } from './room-state';

export interface CreateRoomRequest {
  displayName: string;
  mode: TopologyMode;
}

// Після відкриття першого control-зв'язку (ручний обмін offer/answer); roomCode і via — з offer
export interface JoinRoomRequest {
  roomCode: string;
  displayName: string;
  viaParticipantId: string; // вузол, що створив offer-запрошення
}

export interface LinkStateReport {
  peerId: string;
  state: LinkState;
}

export interface IceServerConfig {
  urls: string[];
  username: string | null;
  credential: string | null;
}

export interface JoinResult {
  success: boolean;
  failure: JoinFailure | null;
  room: RoomState | null;
}
