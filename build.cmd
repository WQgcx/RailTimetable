@echo off
setlocal
for /f "tokens=2 delims=:" %%P in ('chcp') do set "oldcodepage=%%P"
chcp 65001 >nul
pushd "%~dp0" || exit /b 1
set "compiler=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "target=/target:winexe /out:RailTimetableOpen.exe"
if /i "%~1"=="test" set "target=/target:exe /main:OpenChecks /out:OpenChecks.exe verification\OpenChecks.cs verification\MapChecks.cs verification\CalendarChecks.cs"
"%compiler%" /nologo %target% /platform:anycpu /optimize+ /codepage:65001 /win32manifest:app.manifest ^
 /win32icon:CR.ico /resource:CR.ico,CR.ico ^
 /resource:LICENSE,LICENSE /resource:THIRD_PARTY_NOTICES.md,THIRD_PARTY_NOTICES.md ^
 /resource:output_gtfs.zip,output_gtfs.zip ^
 /resource:stations.tsv,stations.tsv /resource:station-pinyin.tsv,station-pinyin.tsv /resource:station-renames.tsv,station-renames.tsv ^
 /resource:rail-lines.tsv,rail-lines.tsv /resource:rail-mileage.tsv,rail-mileage.tsv ^
 /resource:rail-revisions.tsv,rail-revisions.tsv ^
 /resource:rail-national.tsv.gz,rail-national.tsv.gz /resource:rail-pre-yixing.tsv.gz,rail-pre-yixing.tsv.gz ^
 /resource:rail-pre-review.tsv.gz,rail-pre-review.tsv.gz ^
 /resource:rail-junctions.tsv,rail-junctions.tsv /resource:station-track-turns.tsv,station-track-turns.tsv ^
 /resource:rail-geography.bin.gz,rail-geography.bin.gz /resource:china-relief.jpg,china-relief.jpg /resource:china-elevation.bin,china-elevation.bin ^
 "/resource:线路数据说明.txt,rail-source.txt" "/resource:线路数据许可.txt,rail-license.txt" ^
 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll ^
 ConstraintDialog.cs ConstraintRoutes.cs EmuCorridors.cs EndpointFilters.cs ^
 GapRoutes.cs Jingjin.cs JinghaFares.cs PublishedFares.cs ScheduleChoice.cs ManualStopPlan.cs ManualStopsDialog.cs MapBatchDialog.cs ^
 MapBatchRoutes.cs MapCorrections.cs MapCorridors.cs MapPassage.cs MapRouteChoices.cs ^
 MapRouteDialog.cs MapRouteEditor.cs MergeStationsDialog.cs MileageRouting.cs MissingIntervalDialog.cs ^
 Program.cs Period.cs TrainLookup.cs GtfsData.cs GtfsStore.cs RailGo.cs RailGeography.cs RailPerspective.cs ^
 RailRow.cs RailTerrain.cs ReachabilityData.cs ReachabilityDrawing.cs ReachabilityWindow.cs ^
 RouteWindow.cs SettlementDataStore.cs SmartSearch.cs StationCatalog.cs ^
 StationSuggestions.cs StationTrackTurns.cs ThemeMenu.cs TimetableStyle.cs TrainContinuity.cs ^
 TrainMap.cs TrainPairDialog.cs
set "buildresult=%errorlevel%"
if /i "%~1"=="test" if "%buildresult%"=="0" (
 OpenChecks.exe
 if errorlevel 1 set "buildresult=1"
)
chcp %oldcodepage% >nul
popd
exit /b %buildresult%
