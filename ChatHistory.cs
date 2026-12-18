using System.IO;
using System.Security;
using Microsoft.Win32;

namespace AdAstra;

internal sealed class ChatHistory
{
    private const string Path = $@"HKEY_CURRENT_USER\Software\{Program.AppName}\ChatPositions";
    private const string Latest = "LastNormal";
    private readonly Dictionary<string, Point> positions = [];
    private bool writable = true;

    internal bool Enabled { get; private set; }

    internal ChatHistory()
    {
        Enabled = Read("Enabled") is not 0;
    }

    internal void SetEnabled(bool enabled)
    {
        Registry.SetValue(Path, "Enabled", enabled ? 1 : 0, RegistryValueKind.DWord);
        Enabled = enabled;
    }

    internal Point? LastNormal => Find(Latest);

    internal Point? Find(string id)
    {
        if (positions.TryGetValue(id, out var point)) return point;
        if (Read(id) is not long coordinates) return null;
        return positions[id] = new Point((int)(coordinates >> 32), (int)coordinates);
    }

    internal void Remember(string id, Point point, bool intentionalCorner)
    {
        Save(id, point);
        if (!intentionalCorner) Save(Latest, point);
    }

    private object? Read(string name)
    {
        try { return Registry.GetValue(Path, name, null); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return null;
        }
    }

    private void Save(string name, Point point)
    {
        if (Find(name) == point) return;
        positions[name] = point;
        if (!writable) return;
        try
        {
            // Signed desktop coordinates can be negative on monitors left of the primary.
            long coordinates = ((long)point.X << 32) | (uint)point.Y;
            Registry.SetValue(Path, name, coordinates, RegistryValueKind.QWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            writable = false; // Keep remembering placements in this session even if HKCU is read-only.
        }
    }
}
