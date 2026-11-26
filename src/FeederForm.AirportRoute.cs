using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;

namespace WsgStreamFeeder;

internal sealed partial class FeederForm
{
    private readonly EfbRouteSamples efbRoute = new();
    private AirportRoute activePlan;
    private long activePlanAt;
    private AirportRoute loadedFlight;
    private long loadedFlightAt;
    private bool RouteChannelsEnabled => preferences.TextChannels.Concat(preferences.PanelChannels)
        .Any(id => id is "departure_icao" or "arrival_icao");
    private AirportRoute CurrentAirportRoute
    {
        get
        {
            if (model.Latest == null || !RouteChannelsEnabled) return default;
            var now = Environment.TickCount64;
            return AirportRoute.FromSimulator(now - activePlanAt <= 12000 ? activePlan : default,
                now - loadedFlightAt <= 12000 ? loadedFlight : default, efbRoute.Read(now));
        }
    }
    private void ObserveActivePlan(string path)
    {
        activePlan = AirportRoute.ReadPlan(path);
        activePlanAt = Environment.TickCount64;
    }
    private void ObserveLoadedFlight(string path)
    {
        // Deliberately read the simulator-reported FLT only, never its companion PLN.
        loadedFlight = AirportRoute.ReadLoadedFlight(path);
        loadedFlightAt = Environment.TickCount64;
    }

    private void ResetActivePlan() { activePlan = default; activePlanAt = 0; efbRoute.Reset(); }

    private void ResetAirportRoute()
    {
        ResetActivePlan();
        loadedFlight = default;
        loadedFlightAt = 0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct EfbRouteData { public double Departure, Arrival, Sequence; }

    private static void SubscribeEfbRoute(SimConnect sim)
    {
        foreach (var name in new[] { "DEPARTURE", "ARRIVAL", "SEQUENCE" })
            sim.AddToDataDefinition(Definition.EfbRoute, "L:WSGSF_EFB_ROUTE_V1_" + name, "number",
                SIMCONNECT_DATATYPE.FLOAT64, 0, SimConnect.SIMCONNECT_UNUSED);
        sim.RegisterDataDefineStruct<EfbRouteData>(Definition.EfbRoute);
        sim.RequestDataOnSimObject(Request.EfbRoute, Definition.EfbRoute, SimConnect.SIMCONNECT_OBJECT_ID_USER,
            SIMCONNECT_PERIOD.SECOND, SIMCONNECT_DATA_REQUEST_FLAG.DEFAULT, 0, 0, 0);
    }
}
