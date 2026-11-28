using Microsoft.AspNetCore.SignalR;
using WebDashboard.Services;

namespace WebDashboard.Hubs;

public sealed class DashboardHub : Hub
{
    private readonly TelemetryStore _store;

    public DashboardHub(TelemetryStore store)
    {
        _store = store;
    }

    public override async Task OnConnectedAsync()
    {
        await base.OnConnectedAsync();
        await Clients.Caller.SendAsync("SnapshotUpdated", _store.BuildSnapshot());
    }

    public Task RequestSnapshot()
    {
        return Clients.Caller.SendAsync("SnapshotUpdated", _store.BuildSnapshot());
    }
}
