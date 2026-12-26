namespace CloudDrivePlayer.Core;

public sealed class PlaybackQueue
{
    private readonly Random random;
    private string[] ids = Array.Empty<string>();
    private int index = -1;

    public PlaybackQueue(Random? random = null) => this.random = random ?? Random.Shared;
    public string? CurrentId => index >= 0 && index < ids.Length ? ids[index] : null;

    public void SetTracks(IEnumerable<string> trackIds, string? currentId = null)
    {
        ids = trackIds.ToArray();
        index = currentId is null ? -1 : Array.IndexOf(ids, currentId);
        if (index < 0 && ids.Length > 0) index = 0;
    }

    public string? MoveNext(bool repeatCurrent, bool shuffle)
    {
        if (ids.Length == 0) return null;
        if (repeatCurrent && CurrentId is not null) return CurrentId;
        if (shuffle && ids.Length > 1)
        {
            var next = random.Next(ids.Length - 1);
            if (next >= index) next++;
            index = next;
        }
        else index = (Math.Max(index, -1) + 1) % ids.Length;
        return CurrentId;
    }

    public string? MovePrevious()
    {
        if (ids.Length == 0) return null;
        if (index < 0) index = 0;
        else index = Math.Max(0, index - 1);
        return CurrentId;
    }

    public void Select(string id)
    {
        var selected = Array.IndexOf(ids, id);
        if (selected >= 0) index = selected;
    }
}
