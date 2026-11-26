#include <cstdlib>
#include <cstdint>
#include <MSFS/MSFS.h>
#include <MSFS/MSFS_WindowsTypes.h>
#include <MSFS/MSFS_PlannedRoute.h>
#include <MSFS/MSFS_Vars.h>
#include <SimConnect.h>

namespace {
HANDLE connection = 0;
FsLVarId dep{}, arr{}, seq{};
FsUnitId number{};
std::uint32_t sequence = 0;
constexpr DWORD PollEvent = 1;

double encode(const char (&ident)[9])
{
    std::uint64_t value = 0;
    for (int i = 0; i < 9; ++i) {
        auto c = ident[i];
        if (c == 0) return static_cast<double>(value);
        if (i == 8) return 0;
        if (c >= 'a' && c <= 'z') c = static_cast<char>(c - 'a' + 'A');
        const int digit = c >= '0' && c <= '9' ? c - '0' + 1 :
                          c >= 'A' && c <= 'Z' ? c - 'A' + 11 : 0;
        if (!digit) return 0;
        value = value * 37 + digit;
    }
    return 0;
}

void publish(double departure, double arrival)
{
    const auto departureStatus = fsVarsLVarSet(dep, number, departure);
    const auto arrivalStatus = fsVarsLVarSet(arr, number, arrival);
    if (departureStatus != FS_VAR_ERROR_NONE || arrivalStatus != FS_VAR_ERROR_NONE) {
        fsVarsLVarSet(seq, number, 0);
        return;
    }
    if (++sequence == 0) ++sequence;
    fsVarsLVarSet(seq, number, static_cast<double>(sequence));
}

void CALLBACK dispatch(SIMCONNECT_RECV* message, DWORD size, void*)
{
    if (message->dwID != SIMCONNECT_RECV_ID_EVENT || size < sizeof(SIMCONNECT_RECV_EVENT) ||
        static_cast<SIMCONNECT_RECV_EVENT*>(message)->uEventID != PollEvent) return;

    auto* route = fsPlannedRouteGetEfbRoute();
    if (!route) { publish(0, 0); return; }
    publish(encode(route->departureAirport.ident), encode(route->destinationAirport.ident));
    for (int i = 0; route->enrouteLegs && i < route->numEnrouteLegs; ++i)
        std::free(route->enrouteLegs[i].name);
    std::free(route->enrouteLegs);
    std::free(route);
}
}

extern "C" MSFS_CALLBACK void module_init()
{
    number = fsVarsGetUnitId("number");
    dep = fsVarsRegisterLVar("WSGSF_EFB_ROUTE_V1_DEPARTURE");
    arr = fsVarsRegisterLVar("WSGSF_EFB_ROUTE_V1_ARRIVAL");
    seq = fsVarsRegisterLVar("WSGSF_EFB_ROUTE_V1_SEQUENCE");
    fsVarsLVarSet(seq, number, 0);
    if (SimConnect_Open(&connection, "WSG Stream Feeder EFB route", nullptr, 0, 0, 0) != S_OK) return;
    if (SimConnect_SubscribeToSystemEvent(connection, PollEvent, "1sec") != S_OK ||
        SimConnect_CallDispatch(connection, dispatch, nullptr) != S_OK) {
        SimConnect_Close(connection);
        connection = 0;
    }
}

extern "C" MSFS_CALLBACK void module_deinit()
{
    fsVarsLVarSet(seq, number, 0);
    if (connection) SimConnect_Close(connection);
}
