#ifndef _RF2_WEATHER_BRIDGE_H
#define _RF2_WEATHER_BRIDGE_H

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <string>
#include <vector>

struct ExternalWeatherData
{
  bool valid;
  bool hasCloudiness;
  bool hasTemperatureC;
  bool hasWindSpeed;
  bool hasRainMmH;
  double cloudiness;
  double temperatureC;
  double windSpeed;
  double rainMmH;

  ExternalWeatherData()
    : valid(false), hasCloudiness(false), hasTemperatureC(false),
      hasWindSpeed(false), hasRainMmH(false), cloudiness(0.0),
      temperatureC(0.0), windSpeed(0.0), rainMmH(0.0) {}
};

struct WeatherPoint
{
  double secondsFromDatasetStart;
  double temperatureC;
  double precipitationMm;
  double cloudPercent;
  double windSpeedMs;
  bool hasTemperature;
  bool hasPrecipitation;
  bool hasCloud;
  bool hasWind;

  WeatherPoint()
    : secondsFromDatasetStart(0.0), temperatureC(0.0), precipitationMm(0.0),
      cloudPercent(0.0), windSpeedMs(0.0), hasTemperature(false),
      hasPrecipitation(false), hasCloud(false), hasWind(false) {}
};

class WeatherBridge
{
public:
  WeatherBridge();
  ~WeatherBridge();

  bool Start();
  void Stop();
  bool Poll();
  bool GetDatasetWeather(double sessionElapsedSeconds, long sessionType, ExternalWeatherData &data);
  void BeginSession();

  double GetRainMmHMax() const;
  double GetUpdateIntervalSeconds() const;

private:
  bool LoadConfig();

  bool ParseNumber(const char *text, const char *key, double &value) const;
  bool ParseString(const char *text, const char *key, char *value, int valueSize) const;
  bool ParseDatasetPoint(const char *text, int length);
  static DWORD WINAPI PipeThreadProc(LPVOID param);
  static DWORD PipeThreadMain();
  bool ParseIsoDateTime(const char *text, double &serialSeconds) const;
  bool ParseClockTime(const char *text, double &seconds) const;
  void Log(const char *fmt, ...) const;
  const char *GetConfigPath() const;
  static double Lerp(double a, double b, double t);

  bool mStarted;
  double mRainMmHMax;
  char mConfigPath[MAX_PATH];

};

#endif
