using AdaptiveConf.Application.Contracts;

namespace AdaptiveConf.Application.Interfaces;

// Порт компонента RelayElector: чистий вибір relay і порядку наступників, без I/O
public interface IRelayElector
{
    RelayElectionResult Elect(ElectionInput input);
}
