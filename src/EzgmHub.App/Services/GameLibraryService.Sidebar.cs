using EzgmHub.Models;

namespace EzgmHub.Services;

public sealed partial class GameLibraryService
{
    // Quick Menu only displays the active game's artwork. Avoid enriching, sorting and
    // transferring the entire collection every time the secondary renderer starts.
    internal GameEntry[] GetActiveGame(string? id)
    {
        if (string.IsNullOrEmpty(id)) return [];
        lock (_lock)
        {
            var match = _games.FirstOrDefault(g => g.Id == id);
            return match == null ? [] : [match];
        }
    }
}
