#include "rF2OpenMeteoweather.hpp"
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <stdlib.h>
#include <math.h>
#include <algorithm>

#ifndef PIPE_REJECT_REMOTE_CLIENTS
#define PIPE_REJECT_REMOTE_CLIENTS 0x00000008
#endif

static void WeatherBridgeModuleAnchor() {}

// The Named Pipe name is fixed by the plugin and the external tool.
// It is intentionally not configurable through rF2OpenMeteoweather.ini.
static const char * const kWeatherPipeName = "rFactor2WeatherBridge";

// Fallback session starts, used when dataset_start does not carry the
// corresponding start time (the external tool could not obtain it from
// the track GDB): Practice and Qualify start at 13:00, Warmup at 9:30.
static const double kDefaultPracticeStartSeconds = 13.0 * 3600.0;
static const double kDefaultQualifyStartSeconds = 13.0 * 3600.0;
static const double kDefaultWarmupStartSeconds = 9.5 * 3600.0;

struct WeatherBridgeSharedState
{
  CRITICAL_SECTION lock;
  bool initialized;

  HANDLE pipeThread;
  HANDLE stopEvent;
  HANDLE pipeMutex;
  LONG instanceCount;
  bool pipeRunning;
  bool pipeMutexOwned;

  char logPath[MAX_PATH];

  std::vector<std::string> pendingPackets;
  std::vector<WeatherPoint> dataset;
  std::vector<WeatherPoint> pendingDataset;
  double pendingDatasetStartSerialSeconds;
  bool pendingHasDatasetStart;
  double pendingPracticeStartSeconds;
  double pendingQualifyStartSeconds;
  double pendingWarmupStartSeconds;
  double pendingRaceStartSeconds;
  bool pendingHasPracticeStart;
  bool pendingHasQualifyStart;
  bool pendingHasWarmupStart;
  bool pendingHasRaceStart;
  double pendingTimeScale;
  bool pendingLogEnabled;
  double pendingRainMmHForFullScale;
  double pendingQualifyDayOffsetSeconds;
  double pendingWarmupDayOffsetSeconds;
  double pendingRaceDayOffsetSeconds;
  double pendingUpdateIntervalSeconds;
  double pendingTestDayStartSeconds;
  bool pendingHasTestDayStart;
  double practiceStartSeconds;
  double qualifyStartSeconds;
  double warmupStartSeconds;
  double raceStartSeconds;
  bool hasPracticeStart;
  bool hasQualifyStart;
  bool hasWarmupStart;
  bool hasRaceStart;
  double timeScale;
  bool logEnabled;
  double rainMmHForFullScale;
  double qualifyDayOffsetSeconds;
  double warmupDayOffsetSeconds;
  double raceDayOffsetSeconds;
  double updateIntervalSeconds;
  double testDayStartSeconds;
  bool hasTestDayStart;

  double lastWeatherLogTick;

  WeatherBridgeSharedState()
    : initialized(false), pipeThread(NULL), stopEvent(NULL), instanceCount(0),
      pipeRunning(false), pipeMutex(NULL), pipeMutexOwned(false),
      pendingDatasetStartSerialSeconds(0.0), pendingHasDatasetStart(false),
      pendingPracticeStartSeconds(0.0), pendingQualifyStartSeconds(0.0),
      pendingWarmupStartSeconds(0.0), pendingRaceStartSeconds(0.0),
      pendingHasPracticeStart(false), pendingHasQualifyStart(false),
      pendingHasWarmupStart(false), pendingHasRaceStart(false),
      pendingTimeScale(1.0),
      pendingLogEnabled(true), pendingRainMmHForFullScale(20.0),
      pendingQualifyDayOffsetSeconds(0.0),
      pendingWarmupDayOffsetSeconds(0.0),
      pendingRaceDayOffsetSeconds(0.0),
      pendingUpdateIntervalSeconds(1.0),
      pendingTestDayStartSeconds(0.0), pendingHasTestDayStart(false),
      practiceStartSeconds(0.0), qualifyStartSeconds(0.0),
      warmupStartSeconds(0.0), raceStartSeconds(0.0),
      hasPracticeStart(false), hasQualifyStart(false),
      hasWarmupStart(false), hasRaceStart(false),
      timeScale(1.0),
      logEnabled(true), rainMmHForFullScale(20.0),
      qualifyDayOffsetSeconds(0.0), warmupDayOffsetSeconds(0.0),
      raceDayOffsetSeconds(0.0), updateIntervalSeconds(1.0),
      testDayStartSeconds(0.0), hasTestDayStart(false),
      lastWeatherLogTick(-1.0)
  {
    logPath[0] = 0;
  }
};

static WeatherBridgeSharedState gWeatherShared;
static INIT_ONCE gWeatherInitOnce = INIT_ONCE_STATIC_INIT;

static BOOL CALLBACK InitializeWeatherBridgeShared(PINIT_ONCE, PVOID, PVOID *)
{
  InitializeCriticalSection(&gWeatherShared.lock);
  gWeatherShared.initialized = true;
  return TRUE;
}

static void EnsureWeatherBridgeShared()
{
  InitOnceExecuteOnce(&gWeatherInitOnce, InitializeWeatherBridgeShared, NULL, NULL);
}

// Log output is controlled by the external tool: the initial value comes
// from rF2OpenMeteoweather.ini [rF2OpenMeteoweather] LogEnabled (read in LoadConfig),
// and each dataset_start can override it (log_enabled). Default is on,
// which preserves the pre-v10 behaviour.
static bool WeatherBridgeLogEnabled()
{
  EnsureWeatherBridgeShared();

  EnterCriticalSection(&gWeatherShared.lock);
  bool enabled = gWeatherShared.logEnabled;
  LeaveCriticalSection(&gWeatherShared.lock);
  return enabled;
}

// Rain conversion scale (CSV precipitation in mm/h that counts as 100%
// rain in rFactor 2). Like the log switch, the initial value comes from
// rF2OpenMeteoweather.ini ([rF2OpenMeteoweather] RainMmHForFullScale, read in
// LoadConfig) and each dataset_start can override it
// (rain_mmh_for_full_scale), committed at dataset_end.
double WeatherBridge::GetRainMmHMax() const
{
  EnsureWeatherBridgeShared();

  EnterCriticalSection(&gWeatherShared.lock);
  double value = gWeatherShared.rainMmHForFullScale;
  LeaveCriticalSection(&gWeatherShared.lock);
  return value > 0.0 ? value : mRainMmHMax;
}

double WeatherBridge::GetUpdateIntervalSeconds() const
{
  EnsureWeatherBridgeShared();

  EnterCriticalSection(&gWeatherShared.lock);
  double value = gWeatherShared.updateIntervalSeconds;
  LeaveCriticalSection(&gWeatherShared.lock);
  return value >= 1.0 ? value : 1.0;
}

static void WeatherBridgeGlobalLog(const char *fmt, ...)
{
  if(!WeatherBridgeLogEnabled()) return;

  char path[MAX_PATH];
  EnsureWeatherBridgeShared();

  EnterCriticalSection(&gWeatherShared.lock);
  if(gWeatherShared.logPath[0])
    strcpy_s(path, sizeof(path), gWeatherShared.logPath);
  else
    strcpy_s(path, sizeof(path), "rF2OpenMeteoweather.log");
  LeaveCriticalSection(&gWeatherShared.lock);

  FILE *f = fopen(path, "a");
  if(!f) return;

  va_list ap;
  va_start(ap, fmt);
  vfprintf(f, fmt, ap);
  va_end(ap);
  fprintf(f, "\n");
  fclose(f);
}

WeatherBridge::WeatherBridge()
  : mStarted(false), mRainMmHMax(20.0)
{
  mConfigPath[0] = 0;
}

WeatherBridge::~WeatherBridge()
{
  Stop();
}

const char *WeatherBridge::GetConfigPath() const
{
  return mConfigPath[0] ? mConfigPath : "rF2OpenMeteoweather.ini";
}

void WeatherBridge::Log(const char *fmt, ...) const
{
  if(!WeatherBridgeLogEnabled()) return;

  char path[MAX_PATH];
  if(mConfigPath[0])
  {
    strcpy_s(path, sizeof(path), mConfigPath);
    char *slash = strrchr(path, '\\');
    if(!slash) slash = strrchr(path, '/');
    if(slash)
      strcpy_s(slash + 1, sizeof(path) - (slash + 1 - path), "rF2OpenMeteoweather.log");
    else
      strcpy_s(path, sizeof(path), "rF2OpenMeteoweather.log");
  }
  else
    strcpy_s(path, sizeof(path), "rF2OpenMeteoweather.log");

  FILE *f = fopen(path, "a");
  if(!f) return;

  va_list ap;
  va_start(ap, fmt);
  vfprintf(f, fmt, ap);
  va_end(ap);
  fprintf(f, "\n");
  fclose(f);
}

bool WeatherBridge::LoadConfig()
{
  HMODULE module = NULL;
  if(GetModuleHandleExA(
       GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
       GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
       (LPCSTR)&WeatherBridgeModuleAnchor, &module))
  {
    GetModuleFileNameA(module, mConfigPath, sizeof(mConfigPath));
    char *slash = strrchr(mConfigPath, '\\');
    if(slash) *(slash + 1) = 0;
    strcat_s(mConfigPath, sizeof(mConfigPath), "rF2OpenMeteoweather.ini");
  }
  else
    strcpy_s(mConfigPath, sizeof(mConfigPath), "rF2OpenMeteoweather.ini");

  char rainMaxText[32];

  GetPrivateProfileStringA(
    "rF2OpenMeteoweather", "RainMmHForFullScale", "20",
    rainMaxText, sizeof(rainMaxText), GetConfigPath());

  // Initial log switch. The external tool stores its checkbox state in
  // [rF2OpenMeteoweather] LogEnabled of this same ini file and also sends it with
  // every dataset_start (which then overrides this value at runtime).
  char logEnabledText[8];
  GetPrivateProfileStringA(
    "rF2OpenMeteoweather", "LogEnabled", "1",
    logEnabledText, sizeof(logEnabledText), GetConfigPath());

  EnsureWeatherBridgeShared();
  EnterCriticalSection(&gWeatherShared.lock);
  gWeatherShared.logEnabled = (strcmp(logEnabledText, "0") != 0);
  LeaveCriticalSection(&gWeatherShared.lock);

  mRainMmHMax = atof(rainMaxText);

  if(mRainMmHMax <= 0.0) mRainMmHMax = 20.0;

  // The ini value is the initial active scale; dataset_start can
  // override it at runtime (committed at dataset_end).
  EnterCriticalSection(&gWeatherShared.lock);
  gWeatherShared.rainMmHForFullScale = mRainMmHMax;
  gWeatherShared.pendingRainMmHForFullScale = mRainMmHMax;
  LeaveCriticalSection(&gWeatherShared.lock);

  return true;
}

bool WeatherBridge::Start()
{
  if(mStarted) return true;

  LoadConfig();
  EnsureWeatherBridgeShared();

  bool startPipe = false;
  HANDLE threadToStart = NULL;
  HANDLE stopEventToStart = NULL;
  HANDLE mutexHandle = NULL;
  bool mutexOwned = false;

  EnterCriticalSection(&gWeatherShared.lock);

  if(gWeatherShared.instanceCount == 0 && !gWeatherShared.pipeRunning)
  {
    // A named mutex makes the "one pipe server" rule survive DLL
    // reloads or multiple copies of the plugin being loaded in one
    // rFactor 2 process. If another module already owns it, do not
    // create a second pipe and do not spam ERROR_PIPE_BUSY.
    mutexHandle = CreateMutexA(
      NULL, FALSE, "Local\\rFactor2WeatherBridge_Server");

    if(!mutexHandle)
    {
      DWORD error = GetLastError();
      LeaveCriticalSection(&gWeatherShared.lock);
      Log("CreateMutex failed: %lu", error);
      return false;
    }

    DWORD waitResult = WaitForSingleObject(mutexHandle, 0);

    if(waitResult == WAIT_OBJECT_0 || waitResult == WAIT_ABANDONED)
    {
      mutexOwned = true;

      strcpy_s(gWeatherShared.logPath,
               sizeof(gWeatherShared.logPath),
               GetConfigPath());

      char *slash = strrchr(gWeatherShared.logPath, '\\');
      if(!slash) slash = strrchr(gWeatherShared.logPath, '/');

      if(slash)
      {
        strcpy_s(
          slash + 1,
          sizeof(gWeatherShared.logPath) -
            (slash + 1 - gWeatherShared.logPath),
          "rF2OpenMeteoweather.log");
      }
      else
      {
        strcpy_s(
          gWeatherShared.logPath,
          sizeof(gWeatherShared.logPath),
          "rF2OpenMeteoweather.log");
      }

      stopEventToStart = CreateEventA(
        NULL, TRUE, FALSE, NULL);

      if(!stopEventToStart)
      {
        DWORD error = GetLastError();
        ReleaseMutex(mutexHandle);
        CloseHandle(mutexHandle);
        LeaveCriticalSection(&gWeatherShared.lock);
        Log("CreateEvent failed: %lu", error);
        return false;
      }

      gWeatherShared.stopEvent = stopEventToStart;
      gWeatherShared.pipeMutex = mutexHandle;
      gWeatherShared.pipeMutexOwned = true;
      gWeatherShared.pipeRunning = true;

      threadToStart = CreateThread(
        NULL, 0, &WeatherBridge::PipeThreadProc,
        NULL, 0, NULL);

      if(!threadToStart)
      {
        DWORD error = GetLastError();

        gWeatherShared.pipeRunning = false;
        gWeatherShared.stopEvent = NULL;
        gWeatherShared.pipeMutex = NULL;
        gWeatherShared.pipeMutexOwned = false;

        CloseHandle(stopEventToStart);
        ReleaseMutex(mutexHandle);
        CloseHandle(mutexHandle);

        LeaveCriticalSection(&gWeatherShared.lock);
        Log("CreateThread failed: %lu", error);
        return false;
      }

      gWeatherShared.pipeThread = threadToStart;
      startPipe = true;
    }
    else if(waitResult == WAIT_TIMEOUT)
    {
      // Another process/module owns the named server. This is not
      // fatal for the current plugin instance: it may be the older
      // DLL instance that is already serving the same rFactor 2
      // process.
      CloseHandle(mutexHandle);
      mutexHandle = NULL;

      gWeatherShared.pipeRunning = false;

      WeatherBridgeGlobalLog(
        "Named Pipe server ownership is already held by another "
        "WeatherBridge module; this instance will not create a second server.");
    }
    else
    {
      DWORD error = GetLastError();
      CloseHandle(mutexHandle);
      mutexHandle = NULL;
      LeaveCriticalSection(&gWeatherShared.lock);
      Log("WaitForSingleObject(pipe mutex) failed: %lu", error);
      return false;
    }
  }

  ++gWeatherShared.instanceCount;
  mStarted = true;

  size_t datasetCount = gWeatherShared.dataset.size();
  LONG instances = gWeatherShared.instanceCount;
  bool pipeRunning = gWeatherShared.pipeRunning;

  LeaveCriticalSection(&gWeatherShared.lock);

  if(startPipe)
  {
    Log(
      "Started. Created shared Named Pipe \\\\.\\pipe\\%s, instances=%ld, "
      "session start is supplied by the external app, rainFull=%.1f mm/h",
      kWeatherPipeName, instances, mRainMmHMax);
  }
  else
  {
    Log(
      "Started. Shared Named Pipe state: running=%s, instances=%ld, "
      "shared dataset=%u points",
      pipeRunning ? "yes" : "no",
      instances,
      (unsigned)datasetCount);
  }

  return true;
}

void WeatherBridge::Stop()
{
  if(!mStarted) return;

  EnsureWeatherBridgeShared();

  HANDLE threadToStop = NULL;
  HANDLE eventToStop = NULL;
  HANDLE mutexToRelease = NULL;
  bool stopPipe = false;

  EnterCriticalSection(&gWeatherShared.lock);

  mStarted = false;

  if(gWeatherShared.instanceCount > 0)
    --gWeatherShared.instanceCount;

  if(gWeatherShared.instanceCount == 0 &&
     gWeatherShared.pipeRunning)
  {
    stopPipe = true;
    gWeatherShared.pipeRunning = false;

    eventToStop = gWeatherShared.stopEvent;
    threadToStop = gWeatherShared.pipeThread;
    mutexToRelease = gWeatherShared.pipeMutex;

    gWeatherShared.stopEvent = NULL;
    gWeatherShared.pipeThread = NULL;
    gWeatherShared.pipeMutex = NULL;
    gWeatherShared.pipeMutexOwned = false;

    if(eventToStop)
      SetEvent(eventToStop);
  }

  LONG instances = gWeatherShared.instanceCount;

  LeaveCriticalSection(&gWeatherShared.lock);

  if(stopPipe)
  {
    if(threadToStop)
    {
      WaitForSingleObject(threadToStop, 5000);
      CloseHandle(threadToStop);
    }

    if(eventToStop)
      CloseHandle(eventToStop);

    if(mutexToRelease)
    {
      ReleaseMutex(mutexToRelease);
      CloseHandle(mutexToRelease);
    }

    Log(
      "Shared Named Pipe server stopped. instances=%ld",
      instances);
  }
  else
  {
    Log(
      "WeatherBridge instance stopped. Shared Named Pipe remains active, instances=%ld",
      instances);
  }
}

DWORD WINAPI WeatherBridge::PipeThreadProc(LPVOID)
{
  return PipeThreadMain();
}

DWORD WeatherBridge::PipeThreadMain()
{
  EnsureWeatherBridgeShared();

  HANDLE stopEvent = NULL;

  EnterCriticalSection(&gWeatherShared.lock);
  stopEvent = gWeatherShared.stopEvent;
  LeaveCriticalSection(&gWeatherShared.lock);

  char fullPipeName[512];
  sprintf_s(
    fullPipeName, sizeof(fullPipeName),
    "\\\\.\\pipe\\%s", kWeatherPipeName);

  WeatherBridgeGlobalLog(
    "Shared pipe server thread started: %s", fullPipeName);

  while(stopEvent && WaitForSingleObject(stopEvent, 0) != WAIT_OBJECT_0)
  {
    HANDLE pipe = CreateNamedPipeA(
      fullPipeName,
      PIPE_ACCESS_INBOUND | FILE_FLAG_OVERLAPPED,
      PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
      1, 65536, 65536, 0, NULL);

    if(pipe == INVALID_HANDLE_VALUE)
    {
      DWORD error = GetLastError();

      if(error == ERROR_PIPE_BUSY)
      {
        // The named mutex normally prevents this. If it still happens,
        // do not hammer CreateNamedPipe every 250 ms. The current
        // module is not the owner of the pipe, so exit this server
        // thread cleanly.
        WeatherBridgeGlobalLog(
          "Named Pipe server ownership conflict: ERROR_PIPE_BUSY (231). "
          "Server thread will stop instead of retrying.");
      }
      else
      {
        WeatherBridgeGlobalLog(
          "CreateNamedPipe failed: %lu. Server thread will stop.",
          error);
      }

      break;
    }

    HANDLE connectEvent = CreateEventA(NULL, TRUE, FALSE, NULL);
    if(!connectEvent)
    {
      WeatherBridgeGlobalLog(
        "CreateEvent(connect) failed: %lu", GetLastError());
      CloseHandle(pipe);
      if(WaitForSingleObject(stopEvent, 100) == WAIT_OBJECT_0)
        break;
      continue;
    }

    OVERLAPPED ov;
    memset(&ov, 0, sizeof(ov));
    ov.hEvent = connectEvent;

    BOOL connected = ConnectNamedPipe(pipe, &ov) ? TRUE : FALSE;

    if(!connected)
    {
      DWORD error = GetLastError();

      if(error == ERROR_PIPE_CONNECTED)
      {
        connected = TRUE;
        SetEvent(connectEvent);
      }
      else if(error == ERROR_IO_PENDING)
      {
        HANDLE waits[2] = { connectEvent, stopEvent };
        DWORD waitResult = WaitForMultipleObjects(
          2, waits, FALSE, INFINITE);

        if(waitResult == WAIT_OBJECT_0)
        {
          connected = TRUE;
        }
        else
        {
          CancelIoEx(pipe, &ov);
          CloseHandle(connectEvent);
          CloseHandle(pipe);
          break;
        }
      }
      else
      {
        WeatherBridgeGlobalLog(
          "ConnectNamedPipe failed: %lu", error);
      }
    }

    CloseHandle(connectEvent);

    if(!connected)
    {
      CloseHandle(pipe);
      if(WaitForSingleObject(stopEvent, 100) == WAIT_OBJECT_0)
        break;
      continue;
    }

    WeatherBridgeGlobalLog("Named Pipe client connected.");

    std::string receiveBuffer;
    char readBuffer[4096];
    bool connectedOk = true;

    while(
      connectedOk &&
      WaitForSingleObject(stopEvent, 0) != WAIT_OBJECT_0)
    {
      DWORD available = 0;

      if(!PeekNamedPipe(
           pipe, NULL, 0, NULL, &available, NULL))
      {
        DWORD error = GetLastError();
        if(error != ERROR_BROKEN_PIPE)
          WeatherBridgeGlobalLog(
            "PeekNamedPipe failed: %lu", error);
        connectedOk = false;
        break;
      }

      if(available == 0)
      {
        Sleep(5);
        continue;
      }

      DWORD toRead =
        available > sizeof(readBuffer)
          ? (DWORD)sizeof(readBuffer)
          : available;

      DWORD read = 0;

      if(!ReadFile(
           pipe, readBuffer, toRead, &read, NULL) ||
         read == 0)
      {
        DWORD error = GetLastError();
        if(error != ERROR_BROKEN_PIPE)
          WeatherBridgeGlobalLog(
            "ReadFile failed: %lu", error);
        connectedOk = false;
        break;
      }

      receiveBuffer.append(readBuffer, read);

      if(receiveBuffer.size() > 1024 * 1024)
      {
        WeatherBridgeGlobalLog(
          "Named Pipe receive buffer exceeded 1 MB; connection reset.");
        connectedOk = false;
        break;
      }

      for(;;)
      {
        std::string::size_type newline =
          receiveBuffer.find('\n');

        if(newline == std::string::npos)
          break;

        std::string line =
          receiveBuffer.substr(0, newline);

        receiveBuffer.erase(0, newline + 1);

        if(!line.empty() &&
           line[line.size() - 1] == '\r')
          line.erase(line.size() - 1);

        if(line.empty())
          continue;

        if(line.size() >= 4096)
        {
          WeatherBridgeGlobalLog(
            "Named Pipe packet too large; ignored.");
          continue;
        }

        EnterCriticalSection(&gWeatherShared.lock);
        gWeatherShared.pendingPackets.push_back(line);
        LeaveCriticalSection(&gWeatherShared.lock);
      }
    }

    DisconnectNamedPipe(pipe);
    CloseHandle(pipe);
    WeatherBridgeGlobalLog("Named Pipe client disconnected.");
  }

  WeatherBridgeGlobalLog("Shared pipe server thread exiting.");
  return 0;
}


void WeatherBridge::BeginSession()
{
  EnsureWeatherBridgeShared();

  size_t datasetCount = 0;
  double practice = 0.0, qualify = 0.0, warmup = 0.0, race = 0.0;
  bool hp = false, hq = false, hw = false, hr = false;

  EnterCriticalSection(&gWeatherShared.lock);
  datasetCount = gWeatherShared.dataset.size();
  practice = gWeatherShared.practiceStartSeconds;
  qualify = gWeatherShared.qualifyStartSeconds;
  warmup = gWeatherShared.warmupStartSeconds;
  race = gWeatherShared.raceStartSeconds;
  hp = gWeatherShared.hasPracticeStart;
  hq = gWeatherShared.hasQualifyStart;
  hw = gWeatherShared.hasWarmupStart;
  hr = gWeatherShared.hasRaceStart;
  LeaveCriticalSection(&gWeatherShared.lock);

  Log(
    "Session begin. Dataset=%s(%u), starts: Practice=%s%02d:%02d:%02d, Qualify=%s%02d:%02d:%02d, Warmup=%s%02d:%02d:%02d, Race=%s%02d:%02d:%02d",
    datasetCount ? "loaded" : "none",
    (unsigned)datasetCount,
    hp ? "" : "(none)", (int)(practice / 3600.0), (int)(fmod(practice, 3600.0) / 60.0), (int)fmod(practice, 60.0),
    hq ? "" : "(none)", (int)(qualify / 3600.0), (int)(fmod(qualify, 3600.0) / 60.0), (int)fmod(qualify, 60.0),
    hw ? "" : "(none)", (int)(warmup / 3600.0), (int)(fmod(warmup, 3600.0) / 60.0), (int)fmod(warmup, 60.0),
    hr ? "" : "(none)", (int)(race / 3600.0), (int)(fmod(race, 3600.0) / 60.0), (int)fmod(race, 60.0));
}

bool WeatherBridge::ParseNumber(
  const char *text, const char *key, double &value) const
{
  char pattern[64];
  sprintf_s(pattern, sizeof(pattern), "\"%s\"", key);

  const char *p = strstr(text, pattern);
  if(!p) return false;

  p += strlen(pattern);

  while(*p &&
        (*p == ' ' || *p == '\t' ||
         *p == '\r' || *p == '\n' || *p == ':'))
    ++p;

  if(strncmp(p, "null", 4) == 0)
    return false;

  char *end = NULL;
  value = strtod(p, &end);
  return end != p;
}

bool WeatherBridge::ParseString(
  const char *text, const char *key,
  char *value, int valueSize) const
{
  char pattern[64];
  sprintf_s(pattern, sizeof(pattern), "\"%s\"", key);

  const char *p = strstr(text, pattern);
  if(!p) return false;

  p += strlen(pattern);

  while(*p &&
        (*p == ' ' || *p == '\t' ||
         *p == '\r' || *p == '\n' || *p == ':'))
    ++p;

  if(*p != '\"')
    return false;

  ++p;

  const char *end = strchr(p, '\"');
  if(!end) return false;

  int n = (int)(end - p);

  if(n <= 0 || n >= valueSize)
    return false;

  memcpy(value, p, n);
  value[n] = 0;
  return true;
}

bool WeatherBridge::ParseClockTime(
  const char *text, double &seconds) const
{
  int h = 0, m = 0, s = 0;

  if(sscanf_s(text, "%d:%d:%d", &h, &m, &s) < 2)
    return false;

  if(h < 0 || h > 23 ||
     m < 0 || m > 59 ||
     s < 0 || s > 59)
    return false;

  seconds = h * 3600.0 + m * 60.0 + s;
  return true;
}

bool WeatherBridge::ParseIsoDateTime(
  const char *text, double &serialSeconds) const
{
  int y = 0, mo = 0, d = 0;
  int h = 0, mi = 0, s = 0;

  if(sscanf_s(
       text, "%d-%d-%dT%d:%d:%d",
       &y, &mo, &d, &h, &mi, &s) < 5)
    return false;

  if(mo < 1 || mo > 12 ||
     d < 1 || d > 31 ||
     h < 0 || h > 23 ||
     mi < 0 || mi > 59 ||
     s < 0 || s > 59)
    return false;

  int yy = y - (mo <= 2);
  int era = (yy >= 0 ? yy : yy - 399) / 400;
  unsigned yoe = (unsigned)(yy - era * 400);
  unsigned mp = (unsigned)(mo + (mo > 2 ? -3 : 9));
  unsigned doy =
    (153 * mp + 2) / 5 +
    (unsigned)d - 1;
  unsigned doe =
    yoe * 365 + yoe / 4 - yoe / 100 + doy;

  long days =
    (long)(era * 146097 + (int)doe - 719468);

  serialSeconds =
    days * 86400.0 +
    h * 3600.0 +
    mi * 60.0 +
    s;

  return true;
}

bool WeatherBridge::ParseDatasetPoint(
  const char *text, int length)
{
  char buffer[4096];

  if(length <= 0 || length >= (int)sizeof(buffer))
    return false;

  memcpy(buffer, text, length);
  buffer[length] = 0;

  char type[32];

  if(!ParseString(
       buffer, "type", type, sizeof(type)))
    return false;

  EnsureWeatherBridgeShared();

  if(strcmp(type, "dataset_start") == 0)
  {
    char start[64] = "";
    char legacySessionStart[64] = "";
    char practiceStart[64] = "";
    char qualifyStart[64] = "";
    char warmupStart[64] = "";
    char raceStart[64] = "";
    double datasetStartSerial = 0.0;
    double timeScale = 1.0;
    double legacySessionStartSeconds = 0.0;
    double practiceStartSeconds = 0.0;
    double qualifyStartSeconds = 0.0;
    double warmupStartSeconds = 0.0;
    double raceStartSeconds = 0.0;
    double testDayStartSeconds = 0.0;
    bool hasDatasetStart =
      ParseString(
        buffer, "start_datetime",
        start, sizeof(start)) &&
      ParseIsoDateTime(
        start, datasetStartSerial);

    bool hasRaceStart =
      ParseString(buffer, "race_start_time", raceStart, sizeof(raceStart)) &&
      ParseClockTime(raceStart, raceStartSeconds);

    if(!hasRaceStart &&
       ParseString(buffer, "session_start_time", legacySessionStart, sizeof(legacySessionStart)))
    {
      hasRaceStart = ParseClockTime(legacySessionStart, legacySessionStartSeconds);
      if(hasRaceStart)
        raceStartSeconds = legacySessionStartSeconds;
    }

    bool hasPracticeStart =
      ParseString(buffer, "practice_start_time", practiceStart, sizeof(practiceStart)) &&
      ParseClockTime(practiceStart, practiceStartSeconds);
    bool hasQualifyStart =
      ParseString(buffer, "qualify_start_time", qualifyStart, sizeof(qualifyStart)) &&
      ParseClockTime(qualifyStart, qualifyStartSeconds);
    bool hasWarmupStart =
      ParseString(buffer, "warmup_start_time", warmupStart, sizeof(warmupStart)) &&
      ParseClockTime(warmupStart, warmupStartSeconds);

    // Session start fallbacks: when the external tool could not obtain
    // a start time from the track GDB, dataset_start carries no start
    // time for that session. Use 13:00 for Practice and Qualify and
    // 9:30 for Warmup so the dataset still syncs for every session.
    bool practiceStartDefaulted = false;
    if(!hasPracticeStart)
    {
      practiceStartSeconds = kDefaultPracticeStartSeconds;
      hasPracticeStart = true;
      practiceStartDefaulted = true;
    }

    bool qualifyStartDefaulted = false;
    if(!hasQualifyStart)
    {
      qualifyStartSeconds = kDefaultQualifyStartSeconds;
      hasQualifyStart = true;
      qualifyStartDefaulted = true;
    }

    bool warmupStartDefaulted = false;
    if(!hasWarmupStart)
    {
      warmupStartSeconds = kDefaultWarmupStartSeconds;
      hasWarmupStart = true;
      warmupStartDefaulted = true;
    }

    if(ParseNumber(buffer, "time_scale", timeScale) && timeScale > 0.0)
    {
      if(timeScale > 60.0) timeScale = 60.0;
    }
    else
    {
      timeScale = 1.0;
    }

    // TestDay start: the tool sends testday_start_time when the track
    // GDB carries TestDaystart. Without it, TestDay sessions (mSession
    // == 0) use the Practice start time, which the tool itself resolves
    // from TestDaystart when Practice1Start is absent.
    char testDayStart[64] = "";
    bool hasTestDayStart =
      ParseString(buffer, "testday_start_time", testDayStart, sizeof(testDayStart)) &&
      ParseClockTime(testDayStart, testDayStartSeconds);
    if(!hasTestDayStart)
    {
      testDayStartSeconds = practiceStartSeconds;
      hasTestDayStart = hasPracticeStart;
    }

    // Log switch sent by the tool's checkbox: JSON true/false, with a
    // numeric 1/0 also accepted. Absent means keep the current setting.
    bool logEnabled = WeatherBridgeLogEnabled();
    {
      double logNum = 0.0;
      if(ParseNumber(buffer, "log_enabled", logNum))
      {
        logEnabled = (logNum != 0.0);
      }
      else
      {
        const char *lp = strstr(buffer, "\"log_enabled\"");
        if(lp)
        {
          lp = strchr(lp, ':');
          if(lp)
          {
            ++lp;
            while(*lp == ' ' || *lp == '\t') ++lp;
            if(strncmp(lp, "true", 4) == 0) logEnabled = true;
            else if(strncmp(lp, "false", 5) == 0) logEnabled = false;
          }
        }
      }
    }

    // Per-session day offsets in whole days (0 = first CSV day,
    // 1 = second day, 2 = third day) for Qualify / Warmup / Race.
    // Practice/TestDay always use the first day. An absent key means
    // offset 0 (older senders only sent race_day_offset).
    double qualifyDayOffset = 0.0;
    if(!ParseNumber(buffer, "qualify_day_offset", qualifyDayOffset) ||
       qualifyDayOffset < 0.0)
      qualifyDayOffset = 0.0;
    if(qualifyDayOffset > 2.0) qualifyDayOffset = 2.0;

    double warmupDayOffset = 0.0;
    if(!ParseNumber(buffer, "warmup_day_offset", warmupDayOffset) ||
       warmupDayOffset < 0.0)
      warmupDayOffset = 0.0;
    if(warmupDayOffset > 2.0) warmupDayOffset = 2.0;

    double raceDayOffset = 0.0;
    if(!ParseNumber(buffer, "race_day_offset", raceDayOffset) ||
       raceDayOffset < 0.0)
      raceDayOffset = 0.0;
    if(raceDayOffset > 2.0) raceDayOffset = 2.0;

    // Weather update interval in seconds (the AccessWeather commit
    // grid). Absent or invalid means keep the current active value
    // (default 1 second), like rain_mmh_for_full_scale.
    double updateIntervalSeconds = GetUpdateIntervalSeconds();
    {
      double intervalNum = 0.0;
      if(ParseNumber(buffer, "update_interval_seconds", intervalNum) &&
         intervalNum >= 1.0)
        updateIntervalSeconds =
          intervalNum > 3600.0 ? 3600.0 : intervalNum;
    }

    // Rain conversion scale sent by the tool (its RainMmHForFullScale
    // textbox). Absent or invalid means keep the current active value
    // (initially the ini value from LoadConfig).
    double rainMmHForFullScale = GetRainMmHMax();
    {
      double rainNum = 0.0;
      if(ParseNumber(buffer, "rain_mmh_for_full_scale", rainNum) &&
         rainNum > 0.0)
        rainMmHForFullScale = rainNum;
    }

    if(!hasRaceStart)
    {
      Log("Dataset start rejected: race_start_time/session_start_time is missing or invalid");
      return false;
    }

    EnterCriticalSection(&gWeatherShared.lock);

    // Build the new dataset separately. The currently active dataset
    // remains usable while the external app is sending all 72 points.
    // It is atomically replaced only when dataset_end arrives.
    gWeatherShared.pendingDataset.clear();
    gWeatherShared.pendingDatasetStartSerialSeconds =
      datasetStartSerial;
    gWeatherShared.pendingHasDatasetStart =
      hasDatasetStart;
    gWeatherShared.pendingPracticeStartSeconds = practiceStartSeconds;
    gWeatherShared.pendingQualifyStartSeconds = qualifyStartSeconds;
    gWeatherShared.pendingWarmupStartSeconds = warmupStartSeconds;
    gWeatherShared.pendingRaceStartSeconds = raceStartSeconds;
    gWeatherShared.pendingHasPracticeStart = hasPracticeStart;
    gWeatherShared.pendingHasQualifyStart = hasQualifyStart;
    gWeatherShared.pendingHasWarmupStart = hasWarmupStart;
    gWeatherShared.pendingHasRaceStart = hasRaceStart;
    gWeatherShared.pendingTimeScale = timeScale;
    gWeatherShared.pendingLogEnabled = logEnabled;
    gWeatherShared.pendingRainMmHForFullScale = rainMmHForFullScale;
    gWeatherShared.pendingQualifyDayOffsetSeconds =
      qualifyDayOffset * 86400.0;
    gWeatherShared.pendingWarmupDayOffsetSeconds =
      warmupDayOffset * 86400.0;
    gWeatherShared.pendingRaceDayOffsetSeconds =
      raceDayOffset * 86400.0;
    gWeatherShared.pendingUpdateIntervalSeconds =
      updateIntervalSeconds;
    gWeatherShared.pendingTestDayStartSeconds = testDayStartSeconds;
    gWeatherShared.pendingHasTestDayStart = hasTestDayStart;
    // Keep the old active dataset until dataset_end.
    // The new session start times are committed together with the dataset.

    LeaveCriticalSection(&gWeatherShared.lock);

    Log(
      "Dataset start received: first CSV=%s, TestDay=%s, Practice=%s, Qualify=%s (+%d day), Warmup=%s (+%d day), Race=%s (+%d day), update %.0fs, log %s, rain100%%=%.1fmm/h; active dataset remains until dataset_end",
      start[0] ? start : "(missing)",
      testDayStart[0] ? testDayStart : "(practice)",
      practiceStartDefaulted ? "13:00 (fallback)" : practiceStart,
      qualifyStartDefaulted ? "13:00 (fallback)" : qualifyStart,
      (int)qualifyDayOffset,
      warmupStartDefaulted ? "9:30 (fallback)" : warmupStart,
      (int)warmupDayOffset,
      raceStart[0] ? raceStart : legacySessionStart,
      (int)raceDayOffset,
      updateIntervalSeconds,
      logEnabled ? "on" : "off",
      rainMmHForFullScale);

    Log("Dataset time scale: x%.0f", timeScale);

    return true;
  }

  if(strcmp(type, "weather") == 0)
  {
    char dt[64];
    double serial = 0.0;

    if(!ParseString(
         buffer, "datetime", dt, sizeof(dt)) ||
       !ParseIsoDateTime(dt, serial))
      return false;

    WeatherPoint p;

    double datasetStartSerial = 0.0;
    bool hasDatasetStart = false;

    EnterCriticalSection(&gWeatherShared.lock);
    datasetStartSerial =
      gWeatherShared.pendingDatasetStartSerialSeconds;
    hasDatasetStart =
      gWeatherShared.pendingHasDatasetStart;
    LeaveCriticalSection(&gWeatherShared.lock);

    p.secondsFromDatasetStart =
      hasDatasetStart
        ? serial - datasetStartSerial
        : 0.0;

    double v;

    if(ParseNumber(buffer, "temperature_c", v))
    {
      p.temperatureC = v;
      p.hasTemperature = true;
    }

    if(ParseNumber(buffer, "precipitation_mm", v))
    {
      p.precipitationMm = v < 0 ? 0 : v;
      p.hasPrecipitation = true;
    }

    if(ParseNumber(buffer, "cloud_percent", v))
    {
      p.cloudPercent =
        v < 0 ? 0 : (v > 100 ? 100 : v);
      p.hasCloud = true;
    }

    if(ParseNumber(buffer, "wind_speed_ms", v))
    {
      p.windSpeedMs = v < 0 ? 0 : v;
      p.hasWind = true;
    }

    EnterCriticalSection(&gWeatherShared.lock);
    gWeatherShared.pendingDataset.push_back(p);
    LeaveCriticalSection(&gWeatherShared.lock);

    return true;
  }

  if(strcmp(type, "dataset_end") == 0)
  {
    size_t count = 0;

    EnterCriticalSection(&gWeatherShared.lock);

    std::sort(
      gWeatherShared.pendingDataset.begin(),
      gWeatherShared.pendingDataset.end(),
      [](const WeatherPoint &a, const WeatherPoint &b)
      {
        return a.secondsFromDatasetStart <
               b.secondsFromDatasetStart;
      });

    // Atomic dataset replacement under the shared lock.
    gWeatherShared.dataset.swap(
      gWeatherShared.pendingDataset);

    gWeatherShared.practiceStartSeconds =
      gWeatherShared.pendingPracticeStartSeconds;
    gWeatherShared.qualifyStartSeconds =
      gWeatherShared.pendingQualifyStartSeconds;
    gWeatherShared.warmupStartSeconds =
      gWeatherShared.pendingWarmupStartSeconds;
    gWeatherShared.raceStartSeconds =
      gWeatherShared.pendingRaceStartSeconds;
    gWeatherShared.hasPracticeStart =
      gWeatherShared.pendingHasPracticeStart;
    gWeatherShared.hasQualifyStart =
      gWeatherShared.pendingHasQualifyStart;
    gWeatherShared.hasWarmupStart =
      gWeatherShared.pendingHasWarmupStart;
    gWeatherShared.hasRaceStart =
      gWeatherShared.pendingHasRaceStart;
    gWeatherShared.timeScale =
      gWeatherShared.pendingTimeScale > 0.0
        ? gWeatherShared.pendingTimeScale
        : 1.0;
    gWeatherShared.logEnabled =
      gWeatherShared.pendingLogEnabled;
    gWeatherShared.rainMmHForFullScale =
      gWeatherShared.pendingRainMmHForFullScale > 0.0
        ? gWeatherShared.pendingRainMmHForFullScale
        : 20.0;
    gWeatherShared.qualifyDayOffsetSeconds =
      gWeatherShared.pendingQualifyDayOffsetSeconds;
    gWeatherShared.warmupDayOffsetSeconds =
      gWeatherShared.pendingWarmupDayOffsetSeconds;
    gWeatherShared.raceDayOffsetSeconds =
      gWeatherShared.pendingRaceDayOffsetSeconds;
    gWeatherShared.updateIntervalSeconds =
      gWeatherShared.pendingUpdateIntervalSeconds >= 1.0
        ? gWeatherShared.pendingUpdateIntervalSeconds
        : 1.0;
    gWeatherShared.testDayStartSeconds =
      gWeatherShared.pendingTestDayStartSeconds;
    gWeatherShared.hasTestDayStart =
      gWeatherShared.pendingHasTestDayStart;
    count = gWeatherShared.dataset.size();

    // The pending vector now contains the old dataset. Clear it so
    // the next transfer starts with a clean staging area.
    gWeatherShared.pendingDataset.clear();

    LeaveCriticalSection(&gWeatherShared.lock);

    Log(
      "Dataset complete: %u points (atomically committed, shared across all plugin instances)",
      (unsigned)count);

    return true;
  }

  return false;
}


bool WeatherBridge::Poll()
{
  if(!mStarted)
    return false;

  EnsureWeatherBridgeShared();

  std::vector<std::string> packets;

  EnterCriticalSection(&gWeatherShared.lock);
  packets.swap(gWeatherShared.pendingPackets);
  LeaveCriticalSection(&gWeatherShared.lock);

  bool got = false;

  for(size_t i = 0; i < packets.size(); ++i)
  {
    const std::string &packet = packets[i];

    if(packet.find("\"type\"") != std::string::npos &&
       (packet.find("\"weather\"") != std::string::npos ||
        packet.find("\"dataset_start\"") != std::string::npos ||
        packet.find("\"dataset_end\"") != std::string::npos))
    {
      if(ParseDatasetPoint(
           packet.c_str(),
           (int)packet.size()))
        got = true;

      continue;
    }

    // Non-dataset packets are not used by the current tool; ignore them.
  }

  return got;
}


double WeatherBridge::Lerp(
  double a, double b, double t)
{
  return a + (b - a) * t;
}

// Formats seconds as a clock time "HH:MM:SS" (prefixed with "Nd "
// when the value spans into a later day), for readable log lines.
static void FormatClockSeconds(
  double seconds, char *buffer, size_t bufferSize)
{
  double wrapped = fmod(seconds, 86400.0);
  if(wrapped < 0) wrapped += 86400.0;

  const int days = (int)(seconds / 86400.0);
  const int h = (int)(wrapped / 3600.0);
  const int m = (int)(fmod(wrapped, 3600.0) / 60.0);
  const int s = (int)fmod(wrapped, 60.0);

  if(days > 0)
    sprintf_s(buffer, bufferSize, "%dd %02d:%02d:%02d", days, h, m, s);
  else
    sprintf_s(buffer, bufferSize, "%02d:%02d:%02d", h, m, s);
}

bool WeatherBridge::GetDatasetWeather(
  double sessionElapsedSeconds,
  long sessionType,
  ExternalWeatherData &data)
{
  EnsureWeatherBridgeShared();

  std::vector<WeatherPoint> dataset;
  double sessionStartSeconds = 0.0;
  bool hasSessionStart = false;
  double timeScale = 1.0;

  EnterCriticalSection(&gWeatherShared.lock);

  if(gWeatherShared.dataset.empty())
  {
    LeaveCriticalSection(&gWeatherShared.lock);
    return false;
  }

  dataset = gWeatherShared.dataset;
  if(sessionType == 0)
  {
    // TestDay. Before v10 this branch did not exist, so dataset
    // weather was never applied during TestDay sessions at all.
    sessionStartSeconds = gWeatherShared.testDayStartSeconds;
    hasSessionStart = gWeatherShared.hasTestDayStart;
  }
  else if(sessionType >= 1 && sessionType <= 4)
  {
    sessionStartSeconds = gWeatherShared.practiceStartSeconds;
    hasSessionStart = gWeatherShared.hasPracticeStart;
  }
  else if(sessionType >= 5 && sessionType <= 8)
  {
    // Qualify can be shifted to a later CSV day (qualify_day_offset).
    sessionStartSeconds = gWeatherShared.qualifyStartSeconds +
      gWeatherShared.qualifyDayOffsetSeconds;
    hasSessionStart = gWeatherShared.hasQualifyStart;
  }
  else if(sessionType == 9)
  {
    // Warmup can be shifted to a later CSV day (warmup_day_offset).
    sessionStartSeconds = gWeatherShared.warmupStartSeconds +
      gWeatherShared.warmupDayOffsetSeconds;
    hasSessionStart = gWeatherShared.hasWarmupStart;
  }
  else if(sessionType >= 10 && sessionType <= 13)
  {
    // Race can be shifted to a later CSV day (race_day_offset).
    // TestDay and Practice always start on the first day.
    sessionStartSeconds = gWeatherShared.raceStartSeconds +
      gWeatherShared.raceDayOffsetSeconds;
    hasSessionStart = gWeatherShared.hasRaceStart;
  }

  timeScale = gWeatherShared.timeScale > 0.0
    ? gWeatherShared.timeScale
    : 1.0;

  LeaveCriticalSection(&gWeatherShared.lock);

  if(!hasSessionStart)
    return false;

  double target =
    sessionStartSeconds +
    sessionElapsedSeconds * timeScale;

  if(target < 0)
    target = 0;

  const WeatherPoint *a = &dataset.front();
  const WeatherPoint *b = &dataset.back();
  size_t aIndex = 0;
  size_t bIndex = dataset.size() - 1;

  if(target <= a->secondsFromDatasetStart)
  {
    b = a;
    bIndex = aIndex;
  }
  else if(target >= b->secondsFromDatasetStart)
  {
    a = b;
    aIndex = bIndex;
  }
  else
  {
    for(size_t i = 1; i < dataset.size(); ++i)
    {
      if(target <=
         dataset[i].secondsFromDatasetStart)
      {
        a = &dataset[i - 1];
        b = &dataset[i];
        aIndex = i - 1;
        bIndex = i;
        break;
      }
    }
  }

  double span =
    b->secondsFromDatasetStart -
    a->secondsFromDatasetStart;

  double t =
    span > 0
      ? (target - a->secondsFromDatasetStart) / span
      : 0;

  if(t < 0) t = 0;
  if(t > 1) t = 1;

  data = ExternalWeatherData();
  data.valid = true;

  data.hasTemperatureC =
    a->hasTemperature || b->hasTemperature;

  if(data.hasTemperatureC)
    data.temperatureC =
      Lerp(a->temperatureC, b->temperatureC, t);

  data.hasCloudiness =
    a->hasCloud || b->hasCloud;

  if(data.hasCloudiness)
    data.cloudiness =
      Lerp(a->cloudPercent, b->cloudPercent, t) / 100.0;

  data.hasWindSpeed =
    a->hasWind || b->hasWind;

  if(data.hasWindSpeed)
    data.windSpeed =
      Lerp(a->windSpeedMs, b->windSpeedMs, t);

  data.hasRainMmH =
    a->hasPrecipitation || b->hasPrecipitation;

  if(data.hasRainMmH)
    data.rainMmH =
      Lerp(
        a->precipitationMm,
        b->precipitationMm,
        t);

  // Diagnostic output once per session second, at the same pace the
  // weather updates are committed in AccessWeather (1-second grid).
  // Times are logged as clock times (HH:MM:SS) instead of raw seconds,
  // and the bracketing CSV points are identified by index and time.
  bool logNow = false;

  EnterCriticalSection(&gWeatherShared.lock);
  if(floor(sessionElapsedSeconds) != gWeatherShared.lastWeatherLogTick)
  {
    gWeatherShared.lastWeatherLogTick =
      floor(sessionElapsedSeconds);
    logNow = true;
  }
  LeaveCriticalSection(&gWeatherShared.lock);

  if(logNow)
  {
    const char *sessionName =
      (sessionType == 0) ? "TestDay" :
      (sessionType >= 1 && sessionType <= 4) ? "Practice" :
      (sessionType >= 5 && sessionType <= 8) ? "Qualify" :
      (sessionType == 9) ? "Warmup" :
      (sessionType >= 10 && sessionType <= 13) ? "Race" :
      "Session";

    char clockBuffer[32];
    char aBuffer[32];
    char bBuffer[32];
    FormatClockSeconds(target, clockBuffer, sizeof(clockBuffer));
    FormatClockSeconds(
      a->secondsFromDatasetStart, aBuffer, sizeof(aBuffer));
    FormatClockSeconds(
      b->secondsFromDatasetStart, bBuffer, sizeof(bBuffer));

    Log(
      "Weather: %s clock %s (ET %.0f sec, scale x%.0f), "
      "CSV %s -> %s (#%u -> #%u of %u, %.0f%%), "
      "temp %.1f C, rain %.2f mm/h, cloud %.0f%%, wind %.1f m/s",
      sessionName,
      clockBuffer,
      sessionElapsedSeconds,
      timeScale,
      aBuffer,
      bBuffer,
      (unsigned)aIndex,
      (unsigned)bIndex,
      (unsigned)dataset.size(),
      t * 100.0,
      data.temperatureC,
      data.rainMmH,
      data.cloudiness * 100.0,
      data.windSpeed);
  }

  return true;
}
