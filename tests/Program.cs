using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using WsgStreamFeeder;

var count = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAILED: " + description);
    count++;
    Console.WriteLine("PASS: " + description);
}

Check(AirportRoute.PreferSimConnect(new("CYQB", null), new("CYQB", "CYUL")) == new AirportRoute("CYQB", "CYUL"), "EFB fills a missing arrival with matching departure");
Check(AirportRoute.PreferSimConnect(new(null, "CYUL"), new("CYQB", "CYUL")) == new AirportRoute("CYQB", "CYUL"), "EFB fills a missing departure with matching arrival");
Check(AirportRoute.PreferSimConnect(new("CYQB", null), new("CYYZ", "CYUL")) == new AirportRoute("CYQB", null), "unmatched routes are not spliced");
Check(AirportRoute.PreferSimConnect(new("CYQB", null), new(null, "CYUL")) == new AirportRoute("CYQB", null), "missing anchor cannot establish that routes match");
Check(AirportRoute.PreferSimConnect(new("CYQB", "CYUL"), new("CYYZ", "CYOW")) == new AirportRoute("CYQB", "CYUL"), "complete simulator plan wins");
Check(AirportRoute.PreferSimConnect(default, new("CYQB", "CYUL")) == new AirportRoute("CYQB", "CYUL"), "EFB can provide both airports");
long EncodeAirport(string code) => code.Aggregate(0L, (n, c) => 37 * n + " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ".IndexOf(c));
var efb = new EfbRouteSamples();
efb.Observe(4, EncodeAirport("CYQB"), EncodeAirport("CYUL"), 0);
Check(efb.Read(0) == default, "first EFB message alone is not proof of freshness");
efb.Observe(5, EncodeAirport("CYQB"), EncodeAirport("CYUL"), 1000);
Check(efb.Read(2000) == new AirportRoute("CYQB", "CYUL") && efb.Read(6000) == default, "fresh EFB codes expire without advancing heartbeat");
efb.Observe(6, 0, 0, 2000);
Check(efb.Read(2000) == default, "cleared EFB route drops both codes");
efb.Reset();
Check(efb.Read(2001) == default && EfbRouteSamples.Decode(double.NaN) == null, "reset and invalid bridge data are unavailable");
Check(EfbRouteSamples.Decode(EncodeAirport("ABC01234")) == "ABC01234", "eight-character simulator identifiers round trip exactly");
var plnTest = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pln");
try
{
    File.WriteAllText(plnTest, "<SimBase.Document><FlightPlan.FlightPlan><DepartureID> cyqb </DepartureID><DestinationID>CYUL</DestinationID></FlightPlan.FlightPlan></SimBase.Document>");
    Check(AirportRoute.ReadPlan(plnTest) == new AirportRoute("CYQB", "CYUL"), "airport endpoints read from plan XML");
    File.WriteAllText(plnTest, "<SimBase.Document><FlightPlan.FlightPlan><DepartureID>NZ01</DepartureID><ATCWaypoint id='FIX1'/></FlightPlan.FlightPlan></SimBase.Document>");
    Check(AirportRoute.ReadPlan(plnTest) == new AirportRoute("NZ01", null), "no arrival is inferred from a waypoint");
    File.WriteAllText(plnTest, "<!DOCTYPE x><x/>");
    Check(AirportRoute.ReadPlan(plnTest) == default, "DTD is not accepted");
}
finally { File.Delete(plnTest); }
var fltTestDirectory = Directory.CreateTempSubdirectory("wsgsf-route-test").FullName;
var fltTest = Path.Combine(fltTestDirectory, "CustomFlight.FLT");
var staleCompanion = Path.Combine(fltTestDirectory, "CUSTOMFLIGHT.PLN");
try
{
    File.WriteAllText(staleCompanion, "<SimBase.Document><FlightPlan.FlightPlan><DepartureID>CYQB</DepartureID><DestinationID>CYYZ</DestinationID></FlightPlan.FlightPlan></SimBase.Document>");
    File.WriteAllText(fltTest, "[Main]\r\nMissionType=FreeFlight\r\n[Departure]\r\nICAO=LJBO\r\nRunwayNumber=7\r\nRunwayDesignator=NONE\r\n[ATC_Aircraft.0]\r\nActiveFlightPlan=False\r\nRequestedFlightPlan=False\r\nNumberofWaypoints=0");
    var departureOnly = new AirportRoute("LJBO", null);
    var loaded = AirportRoute.ReadLoadedFlight(fltTest);
    Check(loaded == departureOnly && AirportRoute.FromSimulator(default, loaded, default) == departureOnly,
        "departure-only World Map flight shows LJBO and no arrival despite stale sibling PLN");
    Check(AirportRoute.FromSimulator(default, loaded, new("CYQB", "CYYZ")) == departureOnly,
        "EFB route for an unrelated departure cannot add a stale arrival");
    Check(AirportRoute.FromSimulator(default, loaded, new("LJBO", "LJLJ")) == new AirportRoute("LJBO", "LJLJ"),
        "EFB can complete the same route");
    Check(AirportRoute.FromSimulator(new("CYQB", "CYYZ"), loaded, default) == new AirportRoute("CYQB", "CYYZ"),
        "an explicitly active PLN still takes priority over loaded flight");
    File.WriteAllText(fltTest, "[Departure]\nICAO=NZ01\n[Arrival]\nICAO= nz02 \n[GPS_Engine]\nICAO=OLD\n", System.Text.Encoding.Unicode);
    Check(AirportRoute.ReadLoadedFlight(fltTest) == new AirportRoute("NZ01", "NZ02"),
        "FLT reads only the documented Departure and Arrival sections");
    Check(AirportRoute.FromSimulator(new(null, "NZ02"), AirportRoute.ReadLoadedFlight(fltTest), default) == new AirportRoute("NZ01", "NZ02"),
        "verified loaded flight may fill the missing endpoint for a compatible partial active plan");
    File.WriteAllText(fltTest, "[Departure]\nICAO=LJBO\nicao=CYQB\n[Arrival]\nICAO=LJLJ\n[Arrival]\nICAO=LOWG");
    Check(AirportRoute.ReadLoadedFlight(fltTest) == default, "ambiguous endpoint sections or values are ignored");
    Check(AirportRoute.ReadLoadedFlight("CustomFlight.FLT") == default &&
          AirportRoute.ReadLoadedFlight(staleCompanion) == default &&
          AirportRoute.ReadLoadedFlight(@"\\server\share\CustomFlight.FLT") == default, "only reported absolute local FLT files are read");
    File.Delete(fltTest);
    Check(AirportRoute.ReadLoadedFlight(fltTest) == default, "missing reported FLT remains unknown");
}
finally
{
    File.Delete(fltTest);
    File.Delete(staleCompanion);
    Directory.Delete(fltTestDirectory);
}
var airportPrefs = new FeederPreferences();
airportPrefs.TextChannels = ["departure_icao", "arrival_icao"];
airportPrefs.PanelChannels = ["arrival_icao", "tas", "departure_icao"];
var airportFiles = Readings.Files(Readings.Create(null, airportPrefs, airports: new("CYQB", null)), airportPrefs);
Check(airportFiles["departure_icao.txt"] == "CYQB" && airportFiles["arrival_icao.txt"] == "N/A", "the two files export independently without invented values");
Check(PanelPresentation.Rows(airportPrefs.PanelChannels, false).SequenceEqual(airportPrefs.PanelChannels), "airport channels honor selected panel order");

FlightData Sample(double altitude = 12345.6, double heading = 273.6, double speed = 123.6, double vs = 1234.6) => new()
{
    Altitude = altitude * .3048,
    IndicatedAltitude = altitude * .3048,
    Heading = heading,
    GroundSpeed = speed * 1852 / 3600,
    VerticalSpeed = vs * .3048 / 60
};

Check(TestOutput.Format(Sample()) == new TestOutput("12,346", "274°", "124", "▴ 1,235"), "vertical speed formatting and geometric ASL altitude");
Check(TestOutput.Format(Sample(vs: -1234.6)).VerticalSpeed == "▾ 1,235", "descent uses down triangle and positive magnitude");
Check(TestOutput.Format(Sample(vs: -0.4)).VerticalSpeed == "0", "near-zero vertical speed has no arrow");
Check(TestOutput.Format(Sample(altitude: 12344.5, heading: 272.5, speed: 122.5, vs: 1234.5)) == new TestOutput("12,344", "272°", "122", "▴ 1,234"), "midpoints round to even");
Check(TestOutput.Format(Sample(altitude: double.NaN)).Altitude == "N/A", "missing geometric altitude remains unavailable");
Check(TestOutput.Format(Sample(speed: double.NaN)) .Speed == "N/A", "invalid speed yields N/A independently");
Check(TestOutput.Format(Sample(heading: double.NaN)).Heading == "N/A", "invalid heading does not leak NaN into OBS");
Check(TestOutput.Format(Sample(vs: double.NaN)).VerticalSpeed == "N/A", "missing vertical speed is unavailable");
Check(TestOutput.Format(Sample(altitude: -150.6)).Altitude == "-151", "negative altitude is retained");
Check(TestOutput.Format(Sample(heading: 359.8)).Heading == "0°", "heading wraps whole-degree rounding at north");
var originalCulture = CultureInfo.CurrentCulture;
try
{
    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
    Check(TestOutput.Format(Sample()) == new TestOutput("12,346", "274°", "124", "▴ 1,235"), "OBS formatting stays stable across system locales");
}
finally { CultureInfo.CurrentCulture = originalCulture; }

var root = Path.Combine(Path.GetTempPath(), "WSG Stream Feeder-tests-" + Guid.NewGuid().ToString("N"));
try
{
    var writer = new OutputWriter(root);
    var sample = TestOutput.Format(Sample());
    Check(writer.Write(sample.Files()) == null, "creates output folder and four files");
    Check(Directory.GetFiles(root).Select(Path.GetFileName).Order().SequenceEqual(new[] { "altitude_asl.txt", "heading_true.txt", "speed.txt", "vspeed.txt" }.Order()), "exactly the four requested files are produced");
    foreach (var (name, content) in sample.Files())
    {
        Check(File.ReadAllBytes(Path.Combine(root, name)).SequenceEqual(new UTF8Encoding(false).GetBytes(content)), name + " is exact UTF-8 without BOM or newline");
    }
    var altitudePath = Path.Combine(root, "altitude_asl.txt");
    var timestamp = DateTime.UtcNow.AddDays(-1);
    File.SetLastWriteTimeUtc(altitudePath, timestamp);
    var actualTimestamp = File.GetLastWriteTimeUtc(altitudePath);
    Check(writer.Write(sample.Files()) == null && File.GetLastWriteTimeUtc(altitudePath) == actualTimestamp, "unchanged data does not rewrite OBS files");
    File.Delete(Path.Combine(root, "heading_true.txt"));
    Check(writer.Write(sample.Files()) == null && File.ReadAllText(Path.Combine(root, "heading_true.txt")) == "274°", "deleted heading file is recreated");
    var updated = sample with { Altitude = "15,000" };
    using (var locked = new FileStream(altitudePath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        Check(writer.Write(updated.Files())?.Contains("altitude_asl.txt") == true, "reader without delete sharing yields a visible retryable error");
        Check(File.ReadAllText(altitudePath) == sample.Altitude, "failed replacement preserves the previous complete value");
    }
    Check(writer.Write(updated.Files()) == null && File.ReadAllText(altitudePath) == "15,000", "retry after file lock release succeeds");
    Check(!Directory.GetFiles(root, "*.tmp").Any(), "temporary files are cleaned up after write failure");
    File.WriteAllText(Path.Combine(root, "unrelated.txt"), "leave me alone");
    Check(writer.Write(TestOutput.Unavailable.Files()) == null && TestOutput.Unavailable.Files().All(pair => File.ReadAllText(Path.Combine(root, pair.Key)) == "N/A"), "disconnect resets all four files");
    Check(File.ReadAllText(Path.Combine(root, "unrelated.txt")) == "leave me alone", "unrelated output files are untouched");
    var blocker = Path.Combine(root, "blocked-folder");
    File.WriteAllText(blocker, "file instead of directory");
    var blockedWriter = new OutputWriter(blocker);
    Check(blockedWriter.Write(sample.Files()) != null, "invalid output directory is reported");
    File.Delete(blocker);
    Check(blockedWriter.Write(sample.Files()) == null, "output directory failure can recover on a later tick");
}
finally
{
    // Only this test's freshly generated temporary directory is removed.
    if (Directory.Exists(root)) Directory.Delete(root, true);
}
count += await GliderChecks.Run();
count += WindowPlacementChecks.Run();
Console.WriteLine($"All {count} checks passed.");

// A test-only view of the four default filenames, sourced from the production formatter.
record TestOutput(string Altitude, string Heading, string Speed, string VerticalSpeed)
{
    public static TestOutput Unavailable => new("N/A", "N/A", "N/A", "N/A");
    public static TestOutput Format(FlightData data)
    {
        var preferences = new FeederPreferences();
        var files = Readings.Files(Readings.Create(data, preferences), preferences);
        return new(files["altitude_asl.txt"], files["heading_true.txt"], files["speed.txt"], files["vspeed.txt"]);
    }
    public Dictionary<string, string> Files() => new()
    {
        ["altitude_asl.txt"] = Altitude, ["heading_true.txt"] = Heading,
        ["speed.txt"] = Speed, ["vspeed.txt"] = VerticalSpeed
    };
}
