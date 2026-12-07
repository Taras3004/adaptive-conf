import { JoinFailure, TopologyMode } from './enums';
import { RoomState } from './room-state';

export interface CreateRoomRequest {
  displayName: string;
  mode: TopologyMode;
}

export interface JoinRoomRequest {
  entryPoint: string; // адреса бекенду relay із запрошення
  roomCode: string;
  token: string | null;
  displayName: string;
}

export interface JoinResult {
  success: boolean;
  failure: JoinFailure | null;
  room: RoomState | null;
}
