using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace ProjectTracker.API.Hubs
{
    /// <summary>
    /// Live updates for the Call Centre's shared WhatsApp inbox. The server sends "wa" events carrying only ids
    /// ({ conversationId, kind }); the browser then re-reads through the API, which applies the access rules,
    /// so no message text goes to people who may not see it.
    /// </summary>
    [Authorize]
    public class CallCentreHub : Hub
    {
        public const string Group = "call-centre";

        public override async Task OnConnectedAsync()
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, Group);
            await base.OnConnectedAsync();
        }
    }
}
