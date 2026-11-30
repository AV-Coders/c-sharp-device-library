namespace AVCoders.Core;

public interface IHasCommunicationClient
{
    CommunicationClient CommunicationClient { get; }
}

public interface ICommunicationDevice : IHasCommunicationClient
{
    CommunicationState CommunicationState { get; }

    event Action<CommunicationState>? OnCommunicationStateChanged;
}
