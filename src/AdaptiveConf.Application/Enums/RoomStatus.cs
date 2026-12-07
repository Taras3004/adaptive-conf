namespace AdaptiveConf.Application.Enums;

// Стан кімнати (ADR-0002)
public enum RoomStatus
{
    Active,  // є relay (або режим FullMesh)
    NoRelay, // relay втрачено, живих наступників немає: чекаємо повернення ≤ ReturnWindow
    Closed,
}
