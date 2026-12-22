namespace EasyTierDesktop.Backend.Ipc;

public interface IEventPublisher
{
    void Publish(string topic, object payload);
}
