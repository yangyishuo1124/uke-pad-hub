// SPDX-License-Identifier: MIT
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "telemetry.h"
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <chrono>
#include <cwctype>
#include <winrt/Windows.Devices.Bluetooth.h>
#include <winrt/Windows.Devices.Bluetooth.GenericAttributeProfile.h>
#include <winrt/Windows.Devices.Enumeration.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Storage.Streams.h>

static bool ReadTelemetryDword(HKEY root, const wchar_t *subkey, const wchar_t *name, DWORD &out) {
    DWORD bytes = sizeof(out);
    return RegGetValueW(root, subkey, name, RRF_RT_REG_DWORD, nullptr, &out, &bytes) == ERROR_SUCCESS;
}

static bool ReadTelemetryString(HKEY root, const wchar_t *subkey, const wchar_t *name, std::wstring &out) {
    HKEY hKey = nullptr;
    if (RegOpenKeyExW(root, subkey, 0, KEY_READ, &hKey) != ERROR_SUCCESS) return false;
    DWORD type = 0, cb = 0;
    if (RegQueryValueExW(hKey, name, nullptr, &type, nullptr, &cb) != ERROR_SUCCESS ||
        type != REG_SZ || cb < sizeof(wchar_t) || cb > 2048) {
        RegCloseKey(hKey);
        return false;
    }
    std::wstring buf(cb / sizeof(wchar_t), L'\0');
    LSTATUS st = RegQueryValueExW(hKey, name, nullptr, &type, (LPBYTE)buf.data(), &cb);
    RegCloseKey(hKey);
    if (st != ERROR_SUCCESS) return false;
    while (!buf.empty() && buf.back() == L'\0') buf.pop_back();
    out = std::move(buf);
    return true;
}

Telemetry ReadTelemetry() {
    Telemetry result;
    const wchar_t *kBat = L"SYSTEM\\CurrentControlSet\\Services\\uke_battery\\Parameters";
    const wchar_t *kTmp = L"SYSTEM\\CurrentControlSet\\Services\\uke_tsens\\Parameters";
    const wchar_t *kKbd = L"SYSTEM\\CurrentControlSet\\Services\\uke_kbd\\Parameters";

    DWORD v = 0;
    auto rb = [&](const wchar_t *k, const wchar_t *n, int &dst) {
        if (!ReadTelemetryDword(HKEY_LOCAL_MACHINE, k, n, v)) return false;
        dst = static_cast<int>(v);
        return true;
    };

    if (!rb(kBat, L"SocPercent", result.socPct)) result.socPct = -1;
    rb(kBat, L"VbatMv",           result.vbatMv);
    rb(kBat, L"IbatMa",           result.ibatMa);
    rb(kBat, L"RateMw",           result.rateMw);
    rb(kBat, L"PowerState",       result.powerState);
    rb(kBat, L"UsbPresent",       result.usbPresent);
    rb(kBat, L"PmicGlinkOk",      result.pmicGlinkOk);
    rb(kBat, L"PmicTempCentiC",   result.battTempCentiC);
    rb(kBat, L"PmicCycles",       result.cycles);
    rb(kBat, L"PmicSohPct",       result.sohPct);
    rb(kBat, L"PmicDesignMah",    result.designMah);
    rb(kBat, L"PmicFullMah",      result.fullMah);
    rb(kBat, L"PmicAdapterMv",    result.adapterMv);
    rb(kBat, L"PmicAdapterMa",    result.adapterMa);
    rb(kBat, L"PmicAdapterWatts", result.adapterWatts);
    rb(kBat, L"PmicApdoMaxWatts", result.apdoMaxWatts);
    rb(kBat, L"PmicFastchgMode",  result.fastchgMode);
    rb(kBat, L"PmicFastchgActive",result.fastchgActive);
    rb(kBat, L"PmicPdVerified",   result.pdVerified);
    rb(kBat, L"PmicUsbRealType",  result.usbRealType);
    rb(kBat, L"PmicSocDecimal",   result.socDecimal);
    rb(kBat, L"PmicSocDecimalRate", result.socDecimalRate);
    rb(kBat, L"PmicOcvMv",        result.ocvMv);
    rb(kBat, L"PmicChargeMah",    result.chargeMah);
    rb(kBat, L"PmicThermalLevel", result.thermalLevel);
    rb(kBat, L"PmicChgCtrlLimMa", result.chgCtrlLimMa);
    rb(kBat, L"PmicAdapterSvid",  result.adapterSvid);
    rb(kBat, L"PmicCcOrientation",result.ccOrientation);
    rb(kBat, L"PmicNightCharging",result.nightCharging);
    rb(kBat, L"PmicChargeControlEn", result.chargeCtrlEn);
    rb(kBat, L"PmicChargePumpValidMask", result.cpValidMask);
    rb(kBat, L"PmicChargePumpMode", result.cpMode);
    rb(kBat, L"PmicChargePumpMainCurrentRaw", result.cpMainCurrRaw);
    rb(kBat, L"PmicChargePumpSlaveCurrentRaw", result.cpSlaveCurrRaw);
    result.chargePolicyKnown = rb(kBat, L"ChargeSpeedMode", result.chargeSpeedMode) &&
                               rb(kBat, L"ChargeLimitPct", result.chargeLimitPct);
    rb(kBat, L"ChargeLimitPaused",result.chargeLimitPaused);

    // Prefer the coherent snapshot when the battery driver provides it.
    struct DockSnapshot {
        uint32_t version, size, valid, macLow, macHigh, soc, hall3, hall4;
        uint64_t sequence, interruptTime;
    } dock{};
    DWORD bytes = sizeof(dock);
    const auto dockStatus = RegGetValueW(HKEY_LOCAL_MACHINE,
        L"SYSTEM\\CurrentControlSet\\Services\\uke_battery\\Parameters\\PenDockLive",
        L"PenDockSnapshot", RRF_RT_REG_BINARY, nullptr, &dock, &bytes);
    if (dockStatus == ERROR_SUCCESS) {
        ULONGLONG now = 0;
        QueryInterruptTime(&now);
        if (bytes == sizeof(dock) && dock.size == sizeof(dock) && dock.version == 1 &&
            dock.sequence != 0 && dock.interruptTime != 0 && dock.interruptTime <= now &&
            now - dock.interruptTime <= 100000000ULL) {
            result.penDockKnown = (dock.valid & 24u) == 24u;
            result.penDocked = result.penDockKnown && dock.hall3 == 0 && dock.hall4 == 1;
            result.dockMismatch = result.penDockKnown && !result.penDocked &&
                (dock.valid & 3u) == 3u && (dock.macLow || dock.macHigh) &&
                dock.hall3 == dock.hall4 && dock.hall3 <= 1;
            if (result.penDocked && (dock.valid & 4u) && dock.soc <= 100u)
                result.penDockSoc = static_cast<int>(dock.soc);
        }
    } else if (dockStatus == ERROR_FILE_NOT_FOUND || dockStatus == ERROR_PATH_NOT_FOUND) {
        DWORD hall3 = 0, hall4 = 0, soc = 0;
        result.penDockKnown = ReadTelemetryDword(HKEY_LOCAL_MACHINE, kBat, L"PenHall3", hall3) &&
                              ReadTelemetryDword(HKEY_LOCAL_MACHINE, kBat, L"PenHall4", hall4);
        result.penDocked = result.penDockKnown && hall3 == 0 && hall4 == 1;
        if (result.penDocked && ReadTelemetryDword(HKEY_LOCAL_MACHINE, kBat, L"PenSoc", soc) && soc <= 100)
            result.penDockSoc = static_cast<int>(soc);
    }

    /* Live Focus Pen Pro BLE/FE11 status from UkePenProRadio */
    HANDLE radio = OpenMutexW(SYNCHRONIZE, FALSE, L"Local\\UkePenProRadio");
    result.penRadioRunning = radio != nullptr;
    if (radio) CloseHandle(radio);
    {
        const wchar_t *kPen = L"Software\\XiaomiPad7WoA\\PenStatus";
        DWORD dv = 0;
        result.penBleConnected = result.penRadioRunning &&
                                 ReadTelemetryDword(HKEY_CURRENT_USER, kPen, L"Connected", dv) && dv != 0;
        if (result.penBleConnected && ReadTelemetryDword(HKEY_CURRENT_USER, kPen, L"BleBatteryPct", dv) && dv <= 100) {
            result.penBleBattPct = (int)dv;
        } else {
            result.penBleBattPct = -1;
        }
        if (ReadTelemetryDword(HKEY_CURRENT_USER, kPen, L"CapFlags", dv)) result.penCapFlags = dv;
        if (ReadTelemetryDword(HKEY_CURRENT_USER, kPen, L"ConfigAckMask", dv)) result.penAckMask = dv;
        ReadTelemetryString(HKEY_CURRENT_USER, kPen, L"Model", result.penModel);
        ReadTelemetryString(HKEY_CURRENT_USER, kPen, L"Address", result.penAddress);
        ReadTelemetryString(HKEY_CURRENT_USER, kPen, L"FwVersion", result.penFwVersion);
        ReadTelemetryString(HKEY_CURRENT_USER, kPen, L"LastGesture", result.penLastGesture);
    }

    // The kernel link status identifies both M80p and P81c. The Pro radio
    // contributes its BLE battery and settings details, not the default model.
    const bool radioConnected = result.penBleConnected;
    HANDLE pen = CreateFileW(UKE_PEN_DEVICE_PATH, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                             nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (pen != INVALID_HANDLE_VALUE) {
        UKE_PEN_STATUS status{};
        DWORD returned = 0;
        if (DeviceIoControl(pen, IOCTL_UKE_PEN_GET_STATUS, nullptr, 0,
                            &status, sizeof(status), &returned, nullptr) &&
            returned >= offsetof(UKE_PEN_STATUS, State) + sizeof(status.State) &&
            status.Version == UKE_PEN_ABI_VERSION) {
            result.penDriverReady = true;
            result.penBleConnected = status.State.BleConnected != 0;
            if (result.penBleConnected) {
                result.penKind = status.State.BleModel;
                if (result.penKind != UKE_PEN_MODEL_P81C || !radioConnected) {
                    result.penBleBattPct = -1;
                }
            }
        }
        CloseHandle(pen);
    }
    if (result.penBleConnected && result.penKind == 0 && radioConnected) {
        const auto &model = result.penModel;
        if (model.find(L"P81c") != std::wstring::npos || model.find(L"Pro") != std::wstring::npos)
            result.penKind = UKE_PEN_MODEL_P81C;
        else if (model.find(L"M80p") != std::wstring::npos || model == L"Xiaomi Focus Pen")
            result.penKind = UKE_PEN_MODEL_M80P;
    }
    if (!result.penBleConnected) result.penBleBattPct = -1;
    if (!result.penDocked) result.penDockSoc = -1;

    rb(L"SYSTEM\\CurrentControlSet\\Services\\uke_hall\\Parameters",
       L"HallTabletMode", result.tabletMode);
    rb(kKbd, L"TabletHallActive", result.keyboardSuppressed);
    rb(kKbd, L"HostInitDone", result.keyboardReady);
    rb(kKbd, L"AuthCompleted", result.keyboardAuth);
    rb(kTmp, L"CpuMaxMilliC",     result.cpuTempMilliC);
    rb(kTmp, L"GpuMaxMilliC",     result.gpuTempMilliC);
    rb(kTmp, L"DdrTempMilliC",    result.ddrTempMilliC);
    rb(kTmp, L"ValidSensorCount", result.tsensCount);

    result.pogoStatusKnown = rb(kKbd, L"PogoRawStatus", result.pogoRawStatus);
    rb(kKbd, L"IsrCount",         result.pogoIsrCount);
    rb(kKbd, L"KbdVersion",       result.pogoKbdVer);
    rb(kKbd, L"TpVersion",        result.pogoTpVer);

    SYSTEM_POWER_STATUS sps{};
    if (GetSystemPowerStatus(&sps)) {
        if (result.socPct < 0 && sps.BatteryLifePercent <= 100) result.socPct = sps.BatteryLifePercent;
    }

    result.isCharging = (result.usbPresent != 0) || ((result.powerState & 0x05) != 0) || (sps.ACLineStatus == 1);
    double battW = std::abs((double)result.rateMw) / 1000.0;
    double adpW  = (result.adapterMv > 0 && result.adapterMa > 0)
                   ? ((double)result.adapterMv * (double)result.adapterMa / 1000000.0)
                   : (double)result.adapterWatts;
    result.liveWatts = result.isCharging ? std::max(adpW, (result.rateMw > 0) ? battW : 0.0) : battW;

    int negW = std::max({ result.apdoMaxWatts, result.adapterWatts, (int)std::round(result.liveWatts) });
    result.isFastCharging = result.isCharging &&
                           (result.fastchgActive != 0 || result.fastchgMode != 0 ||
                            result.pdVerified != 0 || negW >= 15 || result.adapterMv >= 8000);
    result.displayFastW = negW;
    return result;
}



template<class Operation>
static bool Completed(Operation const &operation) {
    using namespace std::chrono_literals;
    if (operation.wait_for(750ms) == winrt::Windows::Foundation::AsyncStatus::Completed) return true;
    operation.Cancel();
    return false;
}

int ReadFocusPenBleBattery() {
    using namespace winrt::Windows::Devices;
    using namespace Bluetooth;
    using namespace Bluetooth::GenericAttributeProfile;
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        struct Apartment { ~Apartment() { winrt::uninit_apartment(); } } apartment;
        const auto selector = BluetoothLEDevice::GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus::Connected);
        const auto search = Enumeration::DeviceInformation::FindAllAsync(selector);
        if (!Completed(search)) return -1;
        winrt::hstring deviceId;
        for (const auto &item : search.GetResults()) {
            std::wstring name(item.Name());
            std::transform(name.begin(), name.end(), name.begin(),
                           [](wchar_t ch) { return static_cast<wchar_t>(std::towlower(ch)); });
            if (name.find(L"pro") != std::wstring::npos || name.find(L"p81") != std::wstring::npos) continue;
            if (name.find(L"focus pen") == std::wstring::npos && name.find(L"m80p") == std::wstring::npos &&
                name.find(L"焦点触控笔") == std::wstring::npos) continue;
            if (!deviceId.empty()) return -1; // No ambiguous battery attribution.
            deviceId = item.Id();
        }
        if (deviceId.empty()) return -1;
        const auto open = BluetoothLEDevice::FromIdAsync(deviceId);
        if (!Completed(open)) return -1;
        const auto pen = open.GetResults();
        if (!pen || pen.ConnectionStatus() != BluetoothConnectionStatus::Connected) return -1;
        const auto serviceQuery = pen.GetGattServicesForUuidAsync(GattServiceUuids::Battery(), BluetoothCacheMode::Cached);
        if (!Completed(serviceQuery)) return -1;
        const auto services = serviceQuery.GetResults();
        if (services.Status() != GattCommunicationStatus::Success || services.Services().Size() == 0) return -1;
        const auto service = services.Services().GetAt(0);
        const auto charQuery = service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids::BatteryLevel(), BluetoothCacheMode::Cached);
        if (!Completed(charQuery)) return -1;
        const auto chars = charQuery.GetResults();
        if (chars.Status() != GattCommunicationStatus::Success || chars.Characteristics().Size() == 0) return -1;
        const auto read = chars.Characteristics().GetAt(0).ReadValueAsync(BluetoothCacheMode::Uncached);
        if (!Completed(read)) return -1;
        const auto value = read.GetResults();
        if (value.Status() != GattCommunicationStatus::Success || value.Value().Length() != 1) return -1;
        const auto reader = winrt::Windows::Storage::Streams::DataReader::FromBuffer(value.Value());
        const int percent = reader.ReadByte();
        return percent <= 100 ? percent : -1;
    } catch (const winrt::hresult_error &) {
        return -1;
    }
}
