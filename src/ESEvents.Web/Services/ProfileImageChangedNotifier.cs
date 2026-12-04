namespace ESEvents.Web.Services;

public sealed class ProfileImageChangedNotifier
{
    public event Action<Guid>? Changed;

    public void Notify(Guid userId) => Changed?.Invoke(userId);
}
