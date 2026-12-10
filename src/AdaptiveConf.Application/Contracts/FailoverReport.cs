namespace AdaptiveConf.Application.Contracts;

// Вимірювання фронтенду після зміни relay (режим Relay): коли прийшов новий стан і коли декодовано
// перший відеокадр через нового relay. Лише для експериментів; рішень на його основі не приймається.
public sealed record FailoverReport
{
    public required long Epoch { get; init; }
    public Guid? OldRelayId { get; init; }
    public Guid? NewRelayId { get; init; }
    public required bool Planned { get; init; } // старий relay лишився Active — плановий перехід, не відмова
    public required DateTimeOffset StateAppliedAt { get; init; }
    public DateTimeOffset? FirstFrameAt { get; init; } // null — кадру не дочекалися (тайм-аут)
}
