using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WsgStreamFeeder;

public readonly record struct AirportRoute(string? Departure, string? Arrival)
{
    public static string? Normalize(string? text)
    {
        var code = text?.Trim().ToUpperInvariant();
        // MSFS also assigns local identifiers to airfields lacking an official ICAO.
        return code is { Length: >= 1 and <= 8 } &&
            code.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9') ? code : null;
    }

    public static AirportRoute PreferSimConnect(AirportRoute sim, AirportRoute efb)
    {
        if (sim.Departure != null && sim.Arrival != null) return sim;
        if (sim.Departure != null && sim.Departure != efb.Departure ||
            sim.Arrival != null && sim.Arrival != efb.Arrival) return sim;
        return new(sim.Departure ?? efb.Departure, sim.Arrival ?? efb.Arrival);
    }

    // Prioritize the active plan, then the actual loaded flight and a compatible EFB route.
    public static AirportRoute FromSimulator(AirportRoute plan, AirportRoute loadedFlight, AirportRoute efb)
    {
        // Once the active PLN has one endpoint, don't splice a different route into it.
        if (plan != default)
            return PreferSimConnect(PreferSimConnect(plan, efb), loadedFlight);
        return PreferSimConnect(loadedFlight, efb);
    }

    public static AirportRoute ReadLoadedFlight(string? file)
    {
        try
        {
            using var stream = OpenLocalSimulatorFile(file, ".flt");
            if (stream == null || stream.Length is <= 0 or > 1_048_576) return default;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
            string? departure = null, arrival = null;
            var seenSections = new bool[2];
            var duplicateSections = new bool[2];
            var seenIcao = new bool[2];
            var section = -1;
            while (reader.ReadLine() is { } line)
            {
                var entry = line.Trim();
                if (entry.StartsWith('['))
                {
                    section = entry.Equals("[Departure]", StringComparison.OrdinalIgnoreCase) ? 0
                        : entry.Equals("[Arrival]", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
                    if (section >= 0 && seenSections[section]) duplicateSections[section] = true;
                    if (section >= 0) seenSections[section] = true;
                    continue;
                }
                var separator = entry.IndexOf('=');
                if (section < 0 || separator <= 0 || !entry[..separator].Trim().Equals("ICAO", StringComparison.OrdinalIgnoreCase))
                    continue;
                var code = !seenIcao[section] ? Normalize(entry[(separator + 1)..]) : null;
                seenIcao[section] = true;
                if (section == 0) departure = code;
                else arrival = code;
            }
            return new(duplicateSections[0] ? null : departure, duplicateSections[1] ? null : arrival);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return default;
        }
    }

    public static AirportRoute ReadPlan(string? file)
    {
        try
        {
            using var stream = OpenLocalSimulatorFile(file, ".pln");
            if (stream == null) return default;
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000
            });
            var rootElement = XDocument.Load(reader).Root;
            var plan = rootElement?.Elements().FirstOrDefault(e => e.Name.LocalName == "FlightPlan.FlightPlan");
            string? Get(string name) => Normalize(plan?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value);
            return new(Get("DepartureID"), Get("DestinationID"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException)
        {
            return default;
        }
    }
    private static FileStream? OpenLocalSimulatorFile(string? file, string extension)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file) ||
            !file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetPathRoot(file);
        // Only read files on a local fixed drive, never a device path or remote share.
        if (root is not { Length: 3 } || root[1] != ':' || new DriveInfo(root).DriveType != DriveType.Fixed) return null;
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
}

internal sealed class EfbRouteSamples
{
    private double heartbeat;
    private long lastAdvance;
    private AirportRoute route;
    private bool current;

    public void Reset() { heartbeat = 0; current = false; route = default; }

    public void Observe(double sequence, double departure, double arrival, long now)
    {
        if (!double.IsFinite(sequence) || sequence < 1 || sequence > uint.MaxValue || Math.Truncate(sequence) != sequence)
        { Reset(); return; }
        if (sequence == heartbeat) return;
        current = heartbeat != 0;
        heartbeat = sequence;
        lastAdvance = now;
        route = new(Decode(departure), Decode(arrival));
    }

    public AirportRoute Read(long now) => current && now - lastAdvance <= 4500 ? route : default;

    // Eight base-37 characters fit exactly in a SimConnect FLOAT64.
    internal static string? Decode(double encoded)
    {
        if (!double.IsFinite(encoded) || encoded < 1 || encoded >= 3512479453921d || Math.Truncate(encoded) != encoded) return null;
        const string chars = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        Span<char> buffer = stackalloc char[8];
        var value = (ulong)encoded;
        var start = buffer.Length;
        while (value > 0)
        {
            var digit = (int)(value % 37);
            if (digit == 0 || start == 0) return null;
            buffer[--start] = chars[digit];
            value /= 37;
        }
        return AirportRoute.Normalize(new string(buffer[start..]));
    }
}
