// SPDX-License-Identifier: MIT
#pragma once
#include <cstdint>
#include <string>
#include "driver/uke_pen_abi.h"

struct Telemetry {
    int    socPct         = 0;
    int    vbatMv         = 0;
    int    ibatMa         = 0;
    int    rateMw         = 0;
    int    powerState     = 0;
    int    usbPresent     = 0;
    int    pmicGlinkOk    = 0;
    int    battTempCentiC = 0;
    int    cycles         = 0;
    int    sohPct         = 100;
    int    designMah      = 8850;
    int    fullMah        = 8850;
    int    adapterMv      = 0;
    int    adapterMa      = 0;
    int    adapterWatts   = 0;
    int    apdoMaxWatts   = 0;
    int    fastchgMode    = 0;
    int    fastchgActive  = 0;
    int    pdVerified     = 0;
    int    usbRealType    = 0;
    int    socDecimal     = 0;
    int    socDecimalRate = 0;
    int    ocvMv          = 0;
    int    chargeMah      = 0;
    int    thermalLevel   = 0;
    int    chgCtrlLimMa   = 0;
    int    adapterSvid    = 0;
    int    ccOrientation  = 0;
    int    nightCharging  = 0;
    int    chargeCtrlEn   = 1;
    int    cpValidMask    = 0;
    int    cpMode         = 0;
    int    cpMainCurrRaw  = 0;
    int    cpSlaveCurrRaw = 0;
    bool   chargePolicyKnown = false;
    int    chargeSpeedMode = 1;
    int    chargeLimitPct  = 0;
    int    chargeLimitPaused = 0;

    /* Pen dock & BLE live status */
    int    penDockSoc     = -1;
    bool   dockMismatch = false;
    bool   penDockKnown   = false;
    bool   penDocked      = false;
    unsigned penKind      = 0;
    bool   penBleConnected = false;
    bool   penRadioRunning = false;
    bool   penDriverReady = false;
    int    penBleBattPct  = -1;
    uint32_t penCapFlags  = 0;
    uint32_t penAckMask   = 0;
    std::wstring penModel;
    std::wstring penAddress;
    std::wstring penFwVersion;
    std::wstring penLastGesture;

    int    cpuTempMilliC  = 0;
    int    gpuTempMilliC  = 0;
    int    ddrTempMilliC  = 0;
    int    tsensCount     = 0;

    bool   pogoStatusKnown = false;
    int    pogoRawStatus  = 0;
    int    tabletMode     = -1;
    int    keyboardSuppressed = -1;
    int    keyboardReady  = -1;
    int    keyboardAuth   = -1;
    int    pogoIsrCount   = 0;
    int    pogoKbdVer     = 0;
    int    pogoTpVer      = 0;

    bool   isCharging     = false;
    bool   isFastCharging = false;
    double liveWatts      = 0.0;
    int    displayFastW   = 0;
};

Telemetry ReadTelemetry();
int ReadFocusPenBleBattery();
