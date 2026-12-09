#nullable enable
namespace TimePlanning.Pn.Infrastructure.Intect;

public interface IIntectApiClientFactory
{
    IIntectApiClient Create(IntectCredentials credentials);
}
