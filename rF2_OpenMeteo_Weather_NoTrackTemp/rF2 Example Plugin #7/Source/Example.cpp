//���������������������������������������������������������������������������
//�                                                                         �
//� Module: Internals Example Source File                                   �
//�                                                                         �
//� Description: Declarations for the Internals Example Plugin              �
//�                                                                         �
//�                                                                         �
//� This source code module, and all information, data, and algorithms      �
//� associated with it, are part of CUBE technology (tm).                   �
//�                 PROPRIETARY AND CONFIDENTIAL                            �
//� Copyright (c) 1996-2014 Image Space Incorporated.  All rights reserved. �
//�                                                                         �
//�                                                                         �
//� Change history:                                                         �
//�   tag.2005.11.30: created                                               �
//�                                                                         �
//���������������������������������������������������������������������������

#include "Example.hpp"          // corresponding header file
#include <math.h>               // for atan2, sqrt


// plugin information

extern "C" __declspec( dllexport )
const char * __cdecl GetPluginName()                   { return( "rF2OpenMeteoweather" ); }

extern "C" __declspec( dllexport )
PluginObjectType __cdecl GetPluginType()               { return( PO_INTERNALS ); }

extern "C" __declspec( dllexport )
int __cdecl GetPluginVersion()                         { return( 6 ); } // InternalsPluginV06 provides AccessWeather()

extern "C" __declspec( dllexport )
PluginObject * __cdecl CreatePluginObject()            { return( (PluginObject *) new ExampleInternalsPlugin ); }

extern "C" __declspec( dllexport )
void __cdecl DestroyPluginObject( PluginObject *obj )  { delete( (ExampleInternalsPlugin *) obj ); }


// ExampleInternalsPlugin class

void ExampleInternalsPlugin::Startup( long version )
{
  (void)version;

  mGameElapsedTime = 0.0;
  mGameSession = 0;
  mFirstWeatherUpdate = true;
  mLastWeatherApplyTick = -1.0;

  mWeatherBridge.Start();
}


void ExampleInternalsPlugin::Shutdown()
{
  mWeatherBridge.Stop();
}


void ExampleInternalsPlugin::StartSession()
{
  mGameElapsedTime = 0.0;
  mGameSession = 0;
  mFirstWeatherUpdate = true;
  mLastWeatherApplyTick = -1.0;
  mWeatherBridge.BeginSession();
}


void ExampleInternalsPlugin::UpdateScoring( const ScoringInfoV01 &info )
{
  // mCurrentET is the authoritative rFactor 2 session elapsed time.
  // AccessWeather() depends on these two values, so they stay.
  mGameSession = info.mSession;
  mGameElapsedTime = info.mCurrentET;

  // The stock example plugin dumped all scoring info to
  // ExampleInternalsScoringOutput.txt on every update. Removed:
  // nothing in this plugin reads the file.
}


bool ExampleInternalsPlugin::AccessWeather( double trackNodeSize, WeatherControlInfoV01 &info )
{
  (void)trackNodeSize;
  mWeatherBridge.Poll();

  // Commit weather updates on a uniform grid of session elapsed time,
  // spaced by the update interval sent with the dataset
  // (update_interval_seconds, default 1 second). AccessWeather can be
  // called every frame; committing on every call (previously with a
  // multi-second lead time) makes the game's interpolation pace
  // irregular. Now a new target is committed at most once per interval
  // and is reached exactly at the next grid tick.
  const double interval = mWeatherBridge.GetUpdateIntervalSeconds();
  const double tick = floor( mGameElapsedTime / interval ) * interval;
  if( !mFirstWeatherUpdate && tick == mLastWeatherApplyTick )
    return( false );

  ExternalWeatherData data;
  // Prefer the uploaded CSV dataset. The plugin advances through it using the
  // rFactor 2 session elapsed time and interpolates between hourly samples.
  // Sample at the moment the values will be reached (the next tick), so
  // the applied weather matches the game clock at arrival.
  const double sampleET = mFirstWeatherUpdate ? mGameElapsedTime : tick + interval;
  if(!mWeatherBridge.GetDatasetWeather(sampleET, mGameSession, data))
    return false;

  // The API expects a normalized rain value. The dataset carries
  // precipitation in mm/h, converted using RainMmHForFullScale
  // from rF2OpenMeteoweather.ini.
  double rain = 0.0;
  if(data.hasRainMmH)
  {
    rain = data.rainMmH / mWeatherBridge.GetRainMmHMax();
    if(rain < 0.0) rain = 0.0;
    if(rain > 1.0) rain = 1.0;
  }

  // Start from the current game values so omitted fields keep their
  // existing weather instead of unexpectedly resetting it.
  if(data.hasRainMmH)
  {
    for(int r = 0; r < 3; ++r)
      for(int c = 0; c < 3; ++c)
        info.mRaining[r][c] = rain;
  }

  if(data.hasCloudiness)
    info.mCloudiness = data.cloudiness;

  if(data.hasTemperatureC)
    info.mAmbientTempK = data.temperatureC + 273.15;

  if(data.hasWindSpeed)
    info.mWindMaxSpeed = data.windSpeed;

  // rFactor 2 interpolates from the current weather to the values above at mET.
  // The first weather update after StartSession() must be applied immediately
  // so the initial temperature/cloud/wind/rain state is visible at session start.
  // From the second update onward, the values are reached at the next
  // grid tick (one update interval later), keeping the pace of weather
  // changes uniform.
  if(mFirstWeatherUpdate)
  {
    info.mET = 0.0;
    mFirstWeatherUpdate = false;
  }
  else
  {
    info.mET = tick + interval;
  }
  mLastWeatherApplyTick = tick;

  info.mApplyCloudinessInstantly = false;

  return true;
}


