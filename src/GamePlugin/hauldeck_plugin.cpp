// HaulDeck game plugin for Euro Truck Simulator 2 / American Truck Simulator.
//
// Built only on the official SCS SDK. It does three things:
//   1. Telemetry: subscribes to the truck channels HaulDeck shows on the deck.
//   2. Input:     registers a semantical "HaulDeck" input device so deck presses
//                 go straight into the game's controls (no key presses, no
//                 binding, no window focus needed).
//   3. Bridge:    a tiny localhost-only TCP server (127.0.0.1:47801) that the
//                 HaulDeck Host app connects to. One JSON message per line.
//
//   plugin -> host: {"type":"hello",...}  {"type":"state",...}
//   host -> plugin: {"type":"press","action":"lights","holdMs":100}
//
// The game calls everything on its main thread; the bridge runs on its own thread
// and only touches shared data under a mutex.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

// Official SCS SDK headers (downloaded by the build, not stored in this repo).
#include "scssdk_telemetry.h"
#include "scssdk_input.h"
#include "scssdk_input_device.h"
#include "scssdk_input_event.h"
#include "common/scssdk_telemetry_common_channels.h"
#include "common/scssdk_telemetry_truck_common_channels.h"
#include "common/scssdk_telemetry_trailer_common_channels.h"
#include "common/scssdk_telemetry_common_configs.h"
#include "common/scssdk_telemetry_common_gameplay_events.h"

#pragma comment(lib, "Ws2_32.lib")

namespace {

constexpr const char* kPluginVersion = "0.4.0";
constexpr int kMaxHoldMs = 15000;     // safety cap for press-and-hold
constexpr int kMinPressMs = 60;       // a press is always visible to the game for at least this long
constexpr unsigned short kBridgePort = 47801;

using Clock = std::chrono::steady_clock;

// --------------------------------------------------------------------------
// Actions.
//   name     = what the deck sends (stable HaulDeck id)
//   mix      = the game's control name. HaulDeck registers a *semantical*
//              input device, and the stock controls.sii already wires these
//              into the game, e.g.
//                mix light `keyboard.l?0 || ... | semantical.light?0`
//              so presses work with zero binding by the player.
//   display  = label (letters, digits, space, dot only)
// Mix names verified against a stock ATS controls.sii (input_config v32).
// --------------------------------------------------------------------------
struct Action {
    const char* name;
    const char* mix;
    const char* display;
    int defaultHoldMs;
};

const Action kActions[] = {
    // Lights
    {"lights",            "light",        "Lights",              100},
    {"high_beam",         "hblight",      "High Beam",           100},
    {"hazards",           "flasher4way",  "Hazards",             100},
    {"beacon",            "beacon",       "Beacon",              100},
    {"blinker_left",      "lblinker",     "Left Blinker",        100},
    {"blinker_right",     "rblinker",     "Right Blinker",       100},
    {"light_horn",        "lighthorn",    "Flash Lights",        150},
    {"cabin_light",       "cabinlight",   "Cabin Light",         100},

    // Truck
    {"engine",            "engine",       "Engine",              100},
    {"electric",          "engineelect",  "Electric",            100},
    {"parking_brake",     "parkingbrake", "Parking Brake",       100},
    {"wipers",            "wipers",       "Wipers",              100},
    {"horn",              "horn",         "Horn",                400},
    {"air_horn",          "airhorn",      "Air Horn",            600},
    {"diff_lock",         "diflock",      "Diff Lock",           100},

    // Cruise / braking
    {"cruise",            "cruiectrl",    "Cruise Control",      100},
    {"cruise_up",         "cruiectrlinc", "Cruise Faster",       100},
    {"cruise_down",       "cruiectrldec", "Cruise Slower",       100},
    {"cruise_resume",     "cruiectrlres", "Cruise Resume",       100},
    {"engine_brake",      "engbraketog",  "Engine Brake",        100},
    {"retarder_up",       "retarderup",   "Retarder Up",         100},
    {"retarder_down",     "retarderdown", "Retarder Down",       100},
    {"trailer_brake",     "trailerbrake", "Trailer Brake",       400},

    // Suspension
    {"susp_front_up",     "frontsuspup",  "Front Susp Up",       250},
    {"susp_front_down",   "frontsuspdwn", "Front Susp Down",     250},
    {"susp_rear_up",      "rearsuspup",   "Rear Susp Up",        250},
    {"susp_rear_down",    "rearsuspdwn",  "Rear Susp Down",      250},
    {"susp_reset",        "suspreset",    "Susp Reset",          100},

    // Trailer / axles
    {"trailer",           "attach",       "Trailer Attach",      100},
    {"lift_axle",         "liftaxle",     "Lift Axle",           100},
    {"trailer_lift_axle", "liftaxlet",    "Trailer Lift Axle",   100},
    {"trailer_susp_up",   "trlrsuspup",   "Trailer Susp Up",     250},
    {"trailer_susp_down", "trlrsuspdwn",  "Trailer Susp Down",   250},
};
constexpr scs_u32_t kActionCount = sizeof(kActions) / sizeof(kActions[0]);

int FindAction(const std::string& name) {
    for (scs_u32_t i = 0; i < kActionCount; ++i)
        if (name == kActions[i].name) return static_cast<int>(i);
    return -1;
}

// --------------------------------------------------------------------------
// Shared state
// --------------------------------------------------------------------------
struct TruckState {
    bool sdkActive = false;
    bool paused = true;
    float speed = 0;          // m/s
    float cruise = 0;         // m/s, 0 = off
    bool parkingBrake = false, engine = false, electric = false, wipers = false;
    bool lightParking = false, lowBeam = false, highBeam = false, beacon = false;
    bool blinkerLeft = false, blinkerRight = false, hazards = false;
    bool diffLock = false, liftAxle = false, trailerLiftAxle = false;
    bool trailerConnected = false;
    float fuel = 0, fuelRange = 0;
    // Map
    double x = 0, z = 0;          // world position (x east, z south), metres
    float heading = 0;            // 0..1, 0 = north, counter-clockwise
    float navDistance = 0;        // metres left on the GPS route
    float navTime = 0;            // seconds left on the GPS route
    float speedLimit = 0;         // m/s, 0 = none
    bool hasJob = false;
    std::string jobFrom, jobTo, jobFromCompany, jobToCompany, cargo;
    int jobsDone = 0;             // counts deliveries, so the map can name the city you delivered to
};

std::mutex g_stateLock;
TruckState g_state;
std::string g_gameId = "unknown";   // "eut2" or "ats"
std::string g_gameName = "unknown";

// What the bridge thread asks the main thread to do.
enum class PressKind { Tap, Down, Up, ReleaseAll };
struct PendingPress { PressKind kind; scs_u32_t index; int holdMs; };
std::mutex g_pressLock;
std::vector<PendingPress> g_pending;          // filled by bridge thread

// Input state, main thread only.
struct HeldInput { scs_u32_t index; Clock::time_point pressedAt; Clock::time_point releaseAt; };
std::vector<HeldInput> g_held;
std::vector<scs_input_event_t> g_frameEvents;
size_t g_frameEventPos = 0;

std::atomic<bool> g_bridgeRun{false};
std::thread g_bridgeThread;

// --------------------------------------------------------------------------
// Telemetry callbacks (main thread)
// --------------------------------------------------------------------------
SCSAPI_VOID StoreBool(const scs_string_t, const scs_u32_t, const scs_value_t* const value, const scs_context_t context) {
    std::lock_guard<std::mutex> lock(g_stateLock);
    *static_cast<bool*>(context) = value && value->value_bool.value != 0;
}

SCSAPI_VOID StoreFloat(const scs_string_t, const scs_u32_t, const scs_value_t* const value, const scs_context_t context) {
    std::lock_guard<std::mutex> lock(g_stateLock);
    *static_cast<float*>(context) = value ? value->value_float.value : 0.0f;
}

SCSAPI_VOID StorePlacement(const scs_string_t, const scs_u32_t, const scs_value_t* const value, const scs_context_t) {
    if (!value) return;
    std::lock_guard<std::mutex> lock(g_stateLock);
    g_state.x = value->value_dplacement.position.x;
    g_state.z = value->value_dplacement.position.z;
    g_state.heading = value->value_dplacement.orientation.heading;
}

std::string ValueString(const scs_value_t& v) {
    return (v.type == SCS_VALUE_TYPE_string && v.value_string.value) ? v.value_string.value : "";
}

SCSAPI_VOID OnConfiguration(const scs_event_t, const void* const event_info, const scs_context_t) {
    const auto* info = static_cast<const scs_telemetry_configuration_t*>(event_info);
    if (!info || !info->id || std::strcmp(info->id, SCS_TELEMETRY_CONFIG_job) != 0) return;
    std::string from, to, fromCo, toCo, cargo, fromName, toName, fromCoName, toCoName;
    for (const scs_named_value_t* a = info->attributes; a && a->name; ++a) {
        if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_source_city) == 0) from = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_destination_city) == 0) to = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_source_company) == 0) fromCo = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_destination_company) == 0) toCo = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_cargo) == 0) cargo = ValueString(a->value);
        // Readable names (SDK 1.14+) win over the ids above.
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_source_city_name) == 0) fromName = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_destination_city_name) == 0) toName = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_source_company_name) == 0) fromCoName = ValueString(a->value);
        else if (std::strcmp(a->name, SCS_TELEMETRY_CONFIG_ATTRIBUTE_destination_company_name) == 0) toCoName = ValueString(a->value);
    }
    if (!fromName.empty()) from = fromName;
    if (!toName.empty()) to = toName;
    if (!fromCoName.empty()) fromCo = fromCoName;
    if (!toCoName.empty()) toCo = toCoName;
    std::lock_guard<std::mutex> lock(g_stateLock);
    g_state.hasJob = !to.empty();
    g_state.jobFrom = from; g_state.jobTo = to;
    g_state.jobFromCompany = fromCo; g_state.jobToCompany = toCo;
    g_state.cargo = cargo;
}

SCSAPI_VOID OnGameplay(const scs_event_t, const void* const event_info, const scs_context_t) {
    const auto* info = static_cast<const scs_telemetry_gameplay_event_t*>(event_info);
    if (!info || !info->id) return;
    if (std::strcmp(info->id, SCS_TELEMETRY_GAMEPLAY_EVENT_job_delivered) == 0) {
        std::lock_guard<std::mutex> lock(g_stateLock);
        g_state.jobsDone++;
    }
}

SCSAPI_VOID OnPauseEvent(const scs_event_t event, const void* const, const scs_context_t) {
    std::lock_guard<std::mutex> lock(g_stateLock);
    g_state.paused = (event == SCS_TELEMETRY_EVENT_paused);
}

// --------------------------------------------------------------------------
// Input device callbacks (main thread)
// --------------------------------------------------------------------------
void BuildFrameEvents() {
    g_frameEvents.clear();
    g_frameEventPos = 0;
    const auto now = Clock::now();
    const auto minPress = std::chrono::milliseconds(kMinPressMs);

    auto emit = [](scs_u32_t index, bool down) {
        scs_input_event_t ev{};
        ev.input_index = index;
        ev.value_bool.value = down ? 1 : 0;
        g_frameEvents.push_back(ev);
    };
    auto findHeld = [](scs_u32_t index) -> HeldInput* {
        for (auto& h : g_held) if (h.index == index) return &h;
        return nullptr;
    };
    // Releasing right after pressing could land in the same frame and be missed, so keep
    // every press down for at least kMinPressMs.
    auto releaseSoon = [&](HeldInput& h) {
        h.releaseAt = std::max(now, h.pressedAt + minPress);
    };

    std::vector<PendingPress> pending;
    {
        std::lock_guard<std::mutex> lock(g_pressLock);
        pending.swap(g_pending);
    }

    for (const auto& p : pending) {
        switch (p.kind) {
        case PressKind::Tap:
        case PressKind::Down: {
            const auto hold = std::chrono::milliseconds(p.kind == PressKind::Down ? kMaxHoldMs : p.holdMs);
            if (HeldInput* h = findHeld(p.index)) {
                h->releaseAt = now + hold;              // already down: just keep it down longer
            } else {
                emit(p.index, true);
                g_held.push_back({p.index, now, now + hold});
            }
            break;
        }
        case PressKind::Up:
            if (HeldInput* h = findHeld(p.index)) releaseSoon(*h);
            break;
        case PressKind::ReleaseAll:
            for (auto& h : g_held) releaseSoon(h);
            break;
        }
    }

    // Let go of everything whose time is up (never something pressed this same frame).
    for (size_t i = 0; i < g_held.size();) {
        if (g_held[i].releaseAt <= now && g_held[i].pressedAt != now) {
            emit(g_held[i].index, false);
            g_held.erase(g_held.begin() + static_cast<std::ptrdiff_t>(i));
        } else {
            ++i;
        }
    }
}

SCSAPI_RESULT OnInputEvent(scs_input_event_t* const event_info, const scs_u32_t flags, const scs_context_t) {
    if (flags & SCS_INPUT_EVENT_CALLBACK_FLAG_first_in_frame)
        BuildFrameEvents();

    if (g_frameEventPos >= g_frameEvents.size())
        return SCS_RESULT_not_found;

    *event_info = g_frameEvents[g_frameEventPos++];
    return SCS_RESULT_ok;
}

SCSAPI_VOID OnInputActive(const scs_u8_t active, const scs_context_t) {
    if (!active) {
        // Device paused by the game (menus etc.). Drop presses that haven't started, but keep
        // track of held inputs: if we forgot them without sending a release, the game would
        // still think they're down and the next press of that control would do nothing.
        std::lock_guard<std::mutex> lock(g_pressLock);
        g_pending.clear();
    }
}

// --------------------------------------------------------------------------
// Bridge (own thread)
// --------------------------------------------------------------------------
// Escape a game string (city / company / cargo names) for JSON.
std::string Js(const std::string& in) {
    std::string out;
    for (unsigned char c : in) {
        if (c == '"' || c == '\\') { out += '\\'; out += static_cast<char>(c); }
        else if (c < 0x20) out += ' ';
        else out += static_cast<char>(c);
    }
    return out;
}

std::string StateJson() {
    TruckState s;
    std::string gameId;
    {
        std::lock_guard<std::mutex> lock(g_stateLock);
        s = g_state;
        gameId = g_gameId;
    }
    auto b = [](bool v) { return v ? "true" : "false"; };
    char buf[1400];
    std::snprintf(buf, sizeof(buf),
        "{\"type\":\"state\",\"game\":\"%s\",\"sdkActive\":%s,\"paused\":%s,"
        "\"speed\":%.2f,\"cruise\":%.2f,"
        "\"parkingBrake\":%s,\"engine\":%s,\"electric\":%s,\"wipers\":%s,"
        "\"lightParking\":%s,\"lowBeam\":%s,\"highBeam\":%s,\"beacon\":%s,"
        "\"blinkerLeft\":%s,\"blinkerRight\":%s,\"hazards\":%s,"
        "\"diffLock\":%s,\"liftAxle\":%s,\"trailerLiftAxle\":%s,\"trailerConnected\":%s,"
        "\"fuel\":%.1f,\"fuelRange\":%.0f,"
        "\"x\":%.1f,\"z\":%.1f,\"heading\":%.4f,"
        "\"navDistance\":%.0f,\"navTime\":%.0f,\"speedLimit\":%.2f,\"jobsDone\":%d",
        gameId.c_str(), b(s.sdkActive), b(s.paused),
        s.speed, s.cruise,
        b(s.parkingBrake), b(s.engine), b(s.electric), b(s.wipers),
        b(s.lightParking), b(s.lowBeam), b(s.highBeam), b(s.beacon),
        b(s.blinkerLeft), b(s.blinkerRight), b(s.hazards),
        b(s.diffLock), b(s.liftAxle), b(s.trailerLiftAxle), b(s.trailerConnected),
        s.fuel, s.fuelRange,
        s.x, s.z, s.heading,
        s.navDistance, s.navTime, s.speedLimit, s.jobsDone);
    std::string json = buf;
    if (s.hasJob) {
        json += ",\"job\":{\"from\":\"" + Js(s.jobFrom) + "\",\"to\":\"" + Js(s.jobTo) +
                "\",\"fromCompany\":\"" + Js(s.jobFromCompany) + "\",\"toCompany\":\"" + Js(s.jobToCompany) +
                "\",\"cargo\":\"" + Js(s.cargo) + "\"}";
    }
    json += "}";
    return json;
}

std::string HelloJson() {
    std::string actions;
    for (scs_u32_t i = 0; i < kActionCount; ++i) {
        if (i) actions += ",";
        actions += "\"";
        actions += kActions[i].name;
        actions += "\"";
    }
    std::string game, name;
    {
        std::lock_guard<std::mutex> lock(g_stateLock);
        game = g_gameId;
        name = g_gameName;
    }
    return "{\"type\":\"hello\",\"plugin\":\"HaulDeck\",\"version\":\"" + std::string(kPluginVersion) +
           "\",\"game\":\"" + game + "\",\"gameName\":\"" + name + "\",\"actions\":[" + actions + "]}";
}

// Minimal field readers for the few flat messages the host sends.
std::string JsonString(const std::string& line, const char* key) {
    const std::string k = std::string("\"") + key + "\"";
    auto p = line.find(k);
    if (p == std::string::npos) return {};
    p = line.find(':', p + k.size());
    if (p == std::string::npos) return {};
    p = line.find('"', p);
    if (p == std::string::npos) return {};
    auto e = line.find('"', p + 1);
    if (e == std::string::npos) return {};
    return line.substr(p + 1, e - p - 1);
}

int JsonInt(const std::string& line, const char* key, int fallback) {
    const std::string k = std::string("\"") + key + "\"";
    auto p = line.find(k);
    if (p == std::string::npos) return fallback;
    p = line.find(':', p + k.size());
    if (p == std::string::npos) return fallback;
    return std::atoi(line.c_str() + p + 1);
}

void Queue(PressKind kind, scs_u32_t index, int holdMs) {
    std::lock_guard<std::mutex> lock(g_pressLock);
    if (g_pending.size() < 128) g_pending.push_back({kind, index, holdMs});
}

// Messages from the Host app:
//   {"type":"press","action":"lights"}   tap (held for the action's default time, or "holdMs")
//   {"type":"down","action":"engine"}    hold until "up" (safety cap kMaxHoldMs)
//   {"type":"up","action":"engine"}
//   {"type":"release_all"}               let go of everything (deck disconnected)
void HandleLine(const std::string& line) {
    const std::string type = JsonString(line, "type");
    if (type == "release_all") { Queue(PressKind::ReleaseAll, 0, 0); return; }

    const int idx = FindAction(JsonString(line, "action"));
    if (idx < 0) return;
    const auto index = static_cast<scs_u32_t>(idx);

    if (type == "press") {
        int hold = JsonInt(line, "holdMs", kActions[idx].defaultHoldMs);
        if (hold < kMinPressMs) hold = kMinPressMs;
        if (hold > 3000) hold = 3000;
        Queue(PressKind::Tap, index, hold);
    } else if (type == "down") {
        Queue(PressKind::Down, index, kMaxHoldMs);
    } else if (type == "up") {
        Queue(PressKind::Up, index, 0);
    }
}

bool SendAll(SOCKET s, const std::string& line) {
    std::string data = line + "\n";
    const char* p = data.c_str();
    int left = static_cast<int>(data.size());
    while (left > 0) {
        const int n = send(s, p, left, 0);
        if (n == SOCKET_ERROR) return false;
        p += n;
        left -= n;
    }
    return true;
}

void BridgeMain() {
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return;

    SOCKET listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons(kBridgePort);
    inet_pton(AF_INET, "127.0.0.1", &addr.sin_addr);   // localhost only: the Host app does the LAN side

    if (listener == INVALID_SOCKET ||
        bind(listener, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == SOCKET_ERROR ||
        listen(listener, 1) == SOCKET_ERROR) {
        if (listener != INVALID_SOCKET) closesocket(listener);
        WSACleanup();
        return;
    }

    SOCKET client = INVALID_SOCKET;
    std::string inbuf, lastSent;
    auto lastBeat = Clock::now();

    while (g_bridgeRun) {
        fd_set readSet;
        FD_ZERO(&readSet);
        FD_SET(listener, &readSet);
        if (client != INVALID_SOCKET) FD_SET(client, &readSet);
        timeval tv{0, 100 * 1000};   // 100 ms tick
        const int ready = select(0, &readSet, nullptr, nullptr, &tv);

        if (ready > 0 && FD_ISSET(listener, &readSet)) {
            SOCKET incoming = accept(listener, nullptr, nullptr);
            if (incoming != INVALID_SOCKET) {
                if (client != INVALID_SOCKET) closesocket(client);   // newest Host app wins
                client = incoming;
                inbuf.clear();
                lastSent.clear();
                int one = 1;
                setsockopt(client, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&one), sizeof(one));
                if (!SendAll(client, HelloJson())) { closesocket(client); client = INVALID_SOCKET; }
            }
        }

        if (client != INVALID_SOCKET && ready > 0 && FD_ISSET(client, &readSet)) {
            char buf[1024];
            const int n = recv(client, buf, sizeof(buf), 0);
            if (n <= 0) {
                closesocket(client);
                client = INVALID_SOCKET;
                Queue(PressKind::ReleaseAll, 0, 0);
            } else {
                inbuf.append(buf, buf + n);
                size_t nl;
                while ((nl = inbuf.find('\n')) != std::string::npos) {
                    HandleLine(inbuf.substr(0, nl));
                    inbuf.erase(0, nl + 1);
                }
                if (inbuf.size() > 8192) inbuf.clear();   // garbage guard
            }
        }

        if (client != INVALID_SOCKET) {
            const std::string state = StateJson();
            const auto now = Clock::now();
            if (state != lastSent || now - lastBeat > std::chrono::seconds(1)) {
                if (!SendAll(client, state)) {
                    closesocket(client);
                    client = INVALID_SOCKET;
                } else {
                    lastSent = state;
                    lastBeat = now;
                }
            }
        }
    }

    if (client != INVALID_SOCKET) closesocket(client);
    closesocket(listener);
    WSACleanup();
}

void StartBridge() {
    if (g_bridgeRun.exchange(true)) return;
    g_bridgeThread = std::thread(BridgeMain);
}

void StopBridge() {
    if (!g_bridgeRun.exchange(false)) return;
    if (g_bridgeThread.joinable()) g_bridgeThread.join();
}

}  // namespace

// ==========================================================================
// SDK entry points (exported via hauldeck_plugin.def)
// ==========================================================================

SCSAPI_RESULT scs_telemetry_init(const scs_u32_t version, const scs_telemetry_init_params_t* const params) {
    if (version != SCS_TELEMETRY_VERSION_1_00 && version != SCS_TELEMETRY_VERSION_1_01)
        return SCS_RESULT_unsupported;

    const auto* p = static_cast<const scs_telemetry_init_params_v100_t*>(params);

    {
        std::lock_guard<std::mutex> lock(g_stateLock);
        g_gameId = p->common.game_id ? p->common.game_id : "unknown";
        g_gameName = p->common.game_name ? p->common.game_name : "unknown";
        g_state = TruckState{};
    }

    p->register_for_event(SCS_TELEMETRY_EVENT_paused, OnPauseEvent, nullptr);
    p->register_for_event(SCS_TELEMETRY_EVENT_started, OnPauseEvent, nullptr);
    p->register_for_event(SCS_TELEMETRY_EVENT_configuration, OnConfiguration, nullptr);
    if (version >= SCS_TELEMETRY_VERSION_1_01)
        p->register_for_event(SCS_TELEMETRY_EVENT_gameplay, OnGameplay, nullptr);

    auto regFloat = [&](const char* ch, float* field) {
        p->register_for_channel(ch, SCS_U32_NIL, SCS_VALUE_TYPE_float, SCS_TELEMETRY_CHANNEL_FLAG_none, StoreFloat, field);
    };
    auto regBool = [&](const char* ch, bool* field) {
        p->register_for_channel(ch, SCS_U32_NIL, SCS_VALUE_TYPE_bool, SCS_TELEMETRY_CHANNEL_FLAG_none, StoreBool, field);
    };

    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_speed, &g_state.speed);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_cruise_control, &g_state.cruise);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_fuel, &g_state.fuel);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_fuel_range, &g_state.fuelRange);

    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_parking_brake, &g_state.parkingBrake);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_engine_enabled, &g_state.engine);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_electric_enabled, &g_state.electric);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_wipers, &g_state.wipers);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_light_parking, &g_state.lightParking);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_light_low_beam, &g_state.lowBeam);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_light_high_beam, &g_state.highBeam);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_light_beacon, &g_state.beacon);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_lblinker, &g_state.blinkerLeft);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_rblinker, &g_state.blinkerRight);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_hazard_warning, &g_state.hazards);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_differential_lock, &g_state.diffLock);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_lift_axle, &g_state.liftAxle);
    regBool(SCS_TELEMETRY_TRUCK_CHANNEL_trailer_lift_axle, &g_state.trailerLiftAxle);
    regBool("trailer.0.connected", &g_state.trailerConnected);   // first trailer (SDK 1.14+ naming)

    // Map: where the truck is, and the GPS route
    p->register_for_channel(SCS_TELEMETRY_TRUCK_CHANNEL_world_placement, SCS_U32_NIL, SCS_VALUE_TYPE_dplacement,
                            SCS_TELEMETRY_CHANNEL_FLAG_none, StorePlacement, nullptr);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_navigation_distance, &g_state.navDistance);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_navigation_time, &g_state.navTime);
    regFloat(SCS_TELEMETRY_TRUCK_CHANNEL_navigation_speed_limit, &g_state.speedLimit);

    {
        std::lock_guard<std::mutex> lock(g_stateLock);
        g_state.sdkActive = true;
    }

    p->common.log(SCS_LOG_TYPE_message, "[HaulDeck] telemetry ready, bridge on 127.0.0.1:47801");
    StartBridge();
    return SCS_RESULT_ok;
}

SCSAPI_VOID scs_telemetry_shutdown(void) {
    StopBridge();
    std::lock_guard<std::mutex> lock(g_stateLock);
    g_state.sdkActive = false;
}

SCSAPI_RESULT scs_input_init(const scs_u32_t version, const scs_input_init_params_t* const params) {
    if (version != SCS_INPUT_VERSION_1_00)
        return SCS_RESULT_unsupported;

    const auto* p = static_cast<const scs_input_init_params_v100_t*>(params);

    // The SDK copies these during register_device, but keep them static anyway.
    static scs_input_device_input_t inputs[kActionCount];
    for (scs_u32_t i = 0; i < kActionCount; ++i) {
        inputs[i] = scs_input_device_input_t{};
        inputs[i].name = kActions[i].mix;            // semantical: must equal the game's mix name
        inputs[i].display_name = kActions[i].display;
        inputs[i].value_type = SCS_VALUE_TYPE_bool;
    }

    scs_input_device_t device{};
    device.name = "hauldeck";
    device.display_name = "HaulDeck";
    // Semantical: inputs feed the game's controls directly (like Steam Input), no binding UI needed.
    device.type = SCS_INPUT_DEVICE_TYPE_semantical;
    device.input_count = kActionCount;
    device.inputs = inputs;
    device.callback_context = nullptr;
    device.input_active_callback = OnInputActive;
    device.input_event_callback = OnInputEvent;

    if (p->register_device(&device) != SCS_RESULT_ok) {
        p->common.log(SCS_LOG_TYPE_error, "[HaulDeck] failed to register input device");
        return SCS_RESULT_generic_error;
    }

    p->common.log(SCS_LOG_TYPE_message, "[HaulDeck] input device registered");
    return SCS_RESULT_ok;
}

SCSAPI_VOID scs_input_shutdown(void) {
    g_held.clear();
    g_frameEvents.clear();
    g_frameEventPos = 0;
}
