namespace AdaptiveConf.Application.Enums;

// Задається при створенні кімнати і реплікується в RoomState
public enum TopologyMode
{
    FullMesh, // для порівняння: кожен з'єднаний з кожним
    Relay,    // гібрид: медіа йде через relay
}
