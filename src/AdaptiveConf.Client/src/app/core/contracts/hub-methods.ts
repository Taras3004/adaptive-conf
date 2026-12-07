// Серверні методи FrontendHub (AdaptiveConf.Application.Contracts.FrontendHubMethods)
export const FrontendHubMethods = {
  GetNode: 'GetNode',
  CreateRoom: 'CreateRoom',
  JoinRoom: 'JoinRoom',
  LeaveRoom: 'LeaveRoom',
  ReportMetrics: 'ReportMetrics',
  SendSignal: 'SendSignal',
  ReceiveFromNetwork: 'ReceiveFromNetwork',
  LinkStateChanged: 'LinkStateChanged',
  GetIceServers: 'GetIceServers',
} as const;

// Методи, які бекенд викликає на фронтенді (AdaptiveConf.Application.Interfaces.IFrontendHubClient)
export const FrontendClientMethods = {
  SignalReceived: 'SignalReceived',
  ConnectToPeer: 'ConnectToPeer',
  DisconnectFromPeer: 'DisconnectFromPeer',
  SetRole: 'SetRole',
  RoomStateChanged: 'RoomStateChanged',
  SendToNetwork: 'SendToNetwork',
} as const;
