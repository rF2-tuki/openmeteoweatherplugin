//ÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜÜ
//Ý                                                                         Þ
//Ý Module: Internals Example Header File                                   Þ
//Ý                                                                         Þ
//Ý Description: Declarations for the Internals Example Plugin              Þ
//Ý                                                                         Þ
//Ý                                                                         Þ
//Ý This source code module, and all information, data, and algorithms      Þ
//Ý associated with it, are part of CUBE technology (tm).                   Þ
//Ý                 PROPRIETARY AND CONFIDENTIAL                            Þ
//Ý Copyright (c) 1996-2014 Image Space Incorporated.  All rights reserved. Þ
//Ý                                                                         Þ
//Ý                                                                         Þ
//Ý Change history:                                                         Þ
//Ý   tag.2005.11.30: created                                               Þ
//Ý                                                                         Þ
//ßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßßß

#ifndef _INTERNALS_EXAMPLE_H
#define _INTERNALS_EXAMPLE_H

#include "InternalsPlugin.hpp"
#include "rF2OpenMeteoweather.hpp"


// This is used for the app to use the plugin for its intended purpose
class ExampleInternalsPlugin : public InternalsPluginV06  // REMINDER: exported function GetPluginVersion() should return 1 if you are deriving from this InternalsPluginV01, 2 for InternalsPluginV02, etc.
{

 public:

  // Constructor/destructor
  ExampleInternalsPlugin() {}
  ~ExampleInternalsPlugin() {}

  // These are the functions derived from base class InternalsPlugin
  // that can be implemented.
  void Startup( long version );  // game startup
  void Shutdown();               // game shutdown

  void StartSession();           // session has started

  // SCORING OUTPUT
  bool WantsScoringUpdates() { return( true ); } // Required to identify Practice/Qualify/Warmup/Race weather sessions.
  void UpdateScoring( const ScoringInfoV01 &info );

  // WEATHER CONTROL
  bool WantsWeatherAccess() { return( true ); }
  bool AccessWeather( double trackNodeSize, WeatherControlInfoV01 &info );

 private:

  double mGameElapsedTime; // latest rFactor 2 session elapsed time
  long mGameSession; // latest rFactor 2 session type (0 testday, 1-4 practice, 5-8 qual, 9 warmup, 10-13 race)
  bool mFirstWeatherUpdate; // first weather update after StartSession() uses mET=0
  double mLastWeatherApplyTick; // grid tick (floor of ET / update interval, times interval) of the last committed weather update
  WeatherBridge mWeatherBridge;
};


#endif // _INTERNALS_EXAMPLE_H

