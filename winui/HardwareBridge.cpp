/* SPDX-License-Identifier: MIT */
#include "../src/telemetry.h"

struct HubSnapshot {
    int Battery, BatteryMv, BatteryMa, BatteryTemp, BatteryHealth, Cycles;
    int Charging, WattsTenths, PolicyKnown, Speed, Cap, Paused;
    int PenKind, PenConnected, PenBattery, DockKnown, Docked, DockBattery;
    int PogoKnown, Pogo, KeyboardReady, KeyboardAuth, TabletHall, KeyboardSuppressed;
    int TemperatureKnown, Cpu, Gpu, Ddr, PenRadioRunning, PenDriverReady;
    int ChargeProtocol, AdapterMv, AdapterMa, DockMismatch, RateMw;
};

extern "C" __declspec(dllexport) void HubRead(HubSnapshot *out) noexcept
{
    if (!out) return;
    try {
        const auto t = ReadTelemetry();
        *out = { t.socPct, t.vbatMv, t.ibatMa, t.battTempCentiC, t.sohPct, t.cycles, t.isCharging,
            static_cast<int>(t.liveWatts * 10.0), t.chargePolicyKnown, t.chargeSpeedMode,
            t.chargeLimitPct, t.chargeLimitPaused, static_cast<int>(t.penKind),
            t.penBleConnected, t.penBleBattPct, t.penDockKnown, t.penDocked, t.penDockSoc,
            t.pogoStatusKnown, t.pogoRawStatus, t.keyboardReady, t.keyboardAuth, t.tabletMode,
            t.keyboardSuppressed, t.tsensCount, t.cpuTempMilliC, t.gpuTempMilliC, t.ddrTempMilliC, t.penRadioRunning, t.penDriverReady,
            t.isCharging ? t.usbRealType : -1, t.adapterMv, t.adapterMa, t.dockMismatch, t.rateMw };
    } catch (...) {
        *out = {};
        out->Battery = out->PenBattery = out->DockBattery = out->KeyboardReady = out->KeyboardAuth =
            out->TabletHall = out->KeyboardSuppressed = out->ChargeProtocol = -1;
    }
}

extern "C" __declspec(dllexport) int HubReadFocusBattery() noexcept
{
    return ReadFocusPenBleBattery();
}
