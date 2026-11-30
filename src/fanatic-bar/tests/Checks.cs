// Compile with src/*.cs and /main:BarChecks; run beside the isolated exe's assets. Never starts tray/runtime services.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

class BarChecks
{
    [STAThread] static int Main(string[] args)
    {
        try { FanaticBar.Checks(Path.GetFullPath(args[0])); return 0; }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
static partial class FanaticBar
{
    static void Check(bool yes, string why) { if (!yes) throw new Exception(why); }
    static byte[] HexBytes(string hex) { var b=new byte[hex.Length/2]; for(int i=0;i<b.Length;i++) b[i]=Convert.ToByte(hex.Substring(i*2,2),16); return b; }
    public static void Checks(string dir)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Strings.Load("en"); LoadLocalizedArrays(); ui = new SynchronizationContext();
        var points = new List<AccessPoint> { new AccessPoint { Mac = "d8:47:32:45:d0:2c", Rssi = -50 } };
        byte[] request = AppleRequest(points), expected = HexBytes("00010005656e5f55530013636f6d2e6170706c652e6c6f636174696f6e64000a382e312e313242343131000000010000001912130a1164383a34373a33323a34353a64303a326318002001");
        Check(Convert.ToBase64String(request) == Convert.ToBase64String(expected), "Apple wire framing differs from live HTTP 200 request");
        string live = Path.Combine(dir,"apple-response.bin");
        // Recorded HTTP 200 response for the acceptance BSSID (2026-11-06); use a fresh capture when available.
        var decoded = DecodeApple(File.Exists(live) ? File.ReadAllBytes(live) : HexBytes("0001000000010000004312410a1164383a34373a33323a34353a64303a3263122c088098f7f8bcffffffff01108098f7f8bcffffffff0118ffffffffffffffffff0128ffffffffffffffffff01"));
        Check(decoded.Count == 1 && decoded[0].Mac == points[0].Mac, "Live WLOC response BSSID");
        foreach (var f in decoded) Console.WriteLine(Strings.T("geo.decoded", f.Mac, f.Lat.ToString("F8", Inv), f.Lon.ToString("F8", Inv), f.Accuracy));
        Check(AverageApple(decoded, points) == null, "Unknown WLOC sentinel must be rejected");
        var many = new List<AccessPoint>(); for (int i = 0; i < 20; i++) many.Add(points[0]);
        byte[] bigRequest = AppleRequest(many); Check(bigRequest.Length > 255 && bigRequest[46] == 0 && bigRequest[47] == 0 && bigRequest[48] == 1 && bigRequest[49] == 168, "Multi-AP big-endian length");
        var observations = new List<AccessPoint> { new AccessPoint { Mac="00:00:00:00:00:01", Rssi=-40 }, new AccessPoint { Mac="00:00:00:00:00:02", Rssi=-60 }, new AccessPoint { Mac="00:00:00:00:00:03", Rssi=-20 } };
        var fixes = new List<WifiFix> { new WifiFix { Mac=observations[0].Mac, Lat=50.45,Lon=30.52,Accuracy=30 }, new WifiFix { Mac=observations[1].Mac,Lat=50.4501,Lon=30.5201,Accuracy=40 }, new WifiFix { Mac=observations[2].Mac,Lat=40,Lon=-70,Accuracy=20 } };
        var mean = AverageApple(fixes,observations); Check(mean != null && mean.Lat < 50.45005 && mean.Lat >= 50.45, "RSSI weighting/outlier cut");
        var beacon = DecodeBeacon("{\"location\":{\"lat\":50.45,\"lng\":30.52},\"accuracy\":75}");
        Check(beacon.Lat==50.45 && beacon.Lon==30.52 && beacon.Accuracy==75 && BeaconRequest(points).Contains("\"considerIp\":false"), "BeaconDB codec");
        Console.WriteLine("PASS: live Apple wire/decoder, 20-AP framing, unknown sentinel, RSSI/outliers, BeaconDB JSON");

        geoLat = 50.45; geoLon = 30.52;
        var parsed=ParseWeather("{\"timezone\":\"Europe/Kyiv\",\"current\":{\"temperature_2m\":-7.5,\"weather_code\":71,\"is_day\":1},\"hourly\":{\"time\":[\"2026-11-06T10:00\",\"2026-11-06T11:00\"],\"temperature_2m\":[-7.5,null],\"weather_code\":[71,3],\"is_day\":[1,1]}}");
        Check(parsed.Temp==-7.5 && parsed.Code==71 && parsed.Hours.Count==1 && parsed.Hours[0].Time.Hour==10,"Combined weather JSON/null hours");
        var hours = new List<HourForecast>(); for(int i=0;i<24;i++) hours.Add(new HourForecast { Time=DateTime.Today.AddHours(i),Temp=i-7,Code=2,Day=true });
        var cached = new WeatherCache { Lat=geoLat,Lon=geoLon,Place="Test",Tz="Europe/Kyiv",At=DateTime.UtcNow.AddHours(-2),Temp=-7,Code=71,Day=true,Hours=hours };
        string cache = Path.Combine(dir,"test-weather-cache.json"); SaveWeatherCache(cached,cache);
        cached.Temp=12; SaveWeatherCache(cached,cache); // exercise File.Replace as well as first File.Move
        forecast=null; wTempVal=null; LoadWeatherCache(cache);
        Check(forecast!=null && forecast.Count==24 && wTempVal==12 && (DateTime.Now-wOk).TotalMinutes>60 && !File.Exists(cache+".tmp"), "Atomic cache/old startup data");
        using(var popup = new WeatherPopup())
        {
            popup.Preview(); IntPtr handle=popup.Handle; Check(popup.Controls.Count >= 4, "Cache popup content");
            foreach(Control control in popup.Controls) if(control is HourList) typeof(HourList).GetMethod("ScrollTo",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(control,new object[]{5});
            forecast=new List<HourForecast>(hours); forecastAt=DateTime.Now;
            WeatherChanged(); Check(popup.Handle==handle && popup.Visible, "Refresh must preserve popup handle and visibility");
            foreach(Control control in popup.Controls) if(control is HourList) Check(((HourList)control).ScrollPosition==5,"Refresh must preserve hour scroll position");
        }
        Console.WriteLine("PASS: atomic cache create/replace/load, old-cache startup, popup refresh preserves handle");

        using(var bar = new BigBar(true))
        {
            bigBatShown=75; bigVol=60;
            foreach(int height in new[]{48,60,66,72,90})
            {
                bar.Size=new Size(1800,height);
                using(var bmp=new Bitmap(bar.Width,height)) bar.DrawToBitmap(bmp,bar.ClientRectangle);
                int count=bar.SpacerCount(48);
                int natural=(int)typeof(BigBar).GetField("needWidth",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar);
                int minimum=(int)typeof(BigBar).GetField("minimumWidth",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar);
                int expectedCount=Math.Max(1,natural/48); if(expectedCount*48<minimum) expectedCount++;
                Check(count==expectedCount,"Floor spacer count, add one only when minimum gaps cannot fit");
                int width=count*48; bar.Width=width;
                using(var bmp=new Bitmap(width,height)) bar.DrawToBitmap(bmp,bar.ClientRectangle);
                var zones=(List<KeyValuePair<Rectangle,Action<bool,Rectangle>>>)typeof(BigBar).GetField("zones",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar);
                Check(zones.Count==11 && zones[0].Key.Left==0 && zones[zones.Count-1].Key.Right<=width,"Compact strip edges");
                Check(width-zones[zones.Count-1].Key.Right<48,"No empty spacer");
                for(int i=0;i<3;i++) Check(zones[i].Value==(Action<bool,Rectangle>)TaskMgrClick,"CPU/RAM/GPU first, Task Manager/menu action");
                for(int i=1;i<zones.Count;i++)
                {
                    Check(zones[i].Key.Left-zones[i-1].Key.Right>=2,"Zones overlap or gap below 2 px");
                }
                var fitted=zones[3].Key; bar.Measure(); Check(zones[3].Key==fitted,"Measurement must preserve click geometry");
                // Render at the exact minimum: all four protected gaps retain their natural sizes.
                bar.Width=minimum;
                using(var bmp=new Bitmap(minimum,height)) bar.DrawToBitmap(bmp,bar.ClientRectangle);
                int[] protectedIndices={1,2,9,10}; float[] units={6,6,11,11};
                for(int i=0;i<protectedIndices.Length;i++)
                {
                    int index=protectedIndices[i]; float wanted=units[i]*height/66f;
                    int actual=zones[index].Key.Left-zones[index-1].Key.Right;
                    Check(Math.Abs(actual-wanted)<=1,"Protected gap changed at minimum width, height="+height);
                }
                Check(zones[zones.Count-1].Key.Right<=minimum,"Minimum width must contain all zones");
                var gap=typeof(BigBar).GetMethod("Gap",BindingFlags.NonPublic|BindingFlags.Instance);
                foreach(float wanted in new[]{1f,3f*height/66f,6f*height/66f,11f*height/66f})
                {
                    float actual=(float)gap.Invoke(bar,new object[]{wanted,0f,false});
                    Check(Math.Abs(actual-Math.Max(2,0.6f*Math.Max(2,wanted)))<0.001f,"Ordinary gap 60% floor");
                }
                Console.WriteLine("compact height={0} need={1} min={2} room={3} spacers={4}",height,natural,minimum,width,count);
            }
        }
        // Force each degradation, then test headroom, dwell time, and interrupted restores without touching the desktop.
        using(var bar=new BigBar(true))
        {
            bar.Size=new Size(1800,60); DateTime now=new DateTime(2026,11,6);
            var level=typeof(BigBar).GetField("dropLevel",BindingFlags.NonPublic|BindingFlags.Instance);
            int full=bar.SpacerCount(48), previous=full;
            for(int drop=1;drop<=3;drop++)
            {
                int count=bar.ApplyBudget((previous-1)*48,48,now);
                Check((int)level.GetValue(bar)>=drop && count<previous,"Budget must release whole spacers in priority order");
                previous=count;
            }
            int reduced=previous;
            Check(bar.ApplyBudget(full*48,48,now)==reduced,"Restore must wait");
            Check(bar.ApplyBudget(full*48,48,now.AddSeconds(7))==reduced,"No early restore");
            bar.ApplyBudget(reduced*48,48,now.AddSeconds(8));
            Check(bar.ApplyBudget(full*48,48,now.AddSeconds(9))==reduced,"Interrupted headroom resets dwell");
            Check(bar.ApplyBudget(full*48,48,now.AddSeconds(18))>reduced,"Restore after stable headroom with no spare button");
            Check((int)level.GetValue(bar)==0,"Restore all zones when room returns");
        }
        using(var bar=new BigBar(true))
        {
            bar.Size=new Size(1800,72); DateTime now=new DateTime(2026,11,15);
            int full=bar.SpacerCount(48);
            int reduced=bar.ApplyBudget(384,48,now);
            Check(reduced==8,"Severe shortage caps reserved room to keep tail buttons on screen");
            int waiting=bar.ApplyBudget(full*48,48,now.AddSeconds(1));
            Check(waiting<full && bar.ApplyBudget(full*48,48,now.AddSeconds(8.9))<full,"Eight-second dwell");
            Check(bar.ApplyBudget(full*48,48,now.AddSeconds(9))==full,"384 -> full restores all missing width after one dwell, no spare button");
            bar.ApplyBudget(384,48,now.AddSeconds(10));
            bar.ResetGeometry(60);
            foreach(string field in new[]{"dropLevel","stableCount","savedCount"})
                Check((int)typeof(BigBar).GetField(field,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar)==0,"Geometry reset: "+field);
            Check((int)typeof(BigBar).GetField("lastBudget",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar)==-1,"Geometry budget reset");
            Check((DateTime)typeof(BigBar).GetField("restoreSince",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(bar)==DateTime.MinValue,"Geometry restore dwell reset");
            Check(!bar.Visible,"Geometry transition hides the bar");
        }
        Check(FitSpacerCount(800,760,48)==16 && FitSpacerCount(800,780,48)==17,"Floor rule and minimum-gap fallback");
        Check(BarWidthBudget(816,1920,1970,834,834)==766,"Right buttons extending past the taskbar reduce the budget");
        Check(BarWidthBudget(720,1920,1874,834,834)==766,"Shrinking the tray must not create false restore headroom");
        Check(BarWidthBudget(720,1920,1874,834,650)==950,"Released task-button room must restore the budget");
        int bandFloor = 0;
        Check(SafeBarWidthBudget(960,1920,1968,832,650,832,ref bandFloor)==912 && bandFloor==832,"Overflow must use actual tail room and learn Explorer's minimum task-band allocation");
        Check(SafeBarWidthBudget(864,1920,1872,832,650,832,ref bandFloor)==912,"Do not repeatedly restore into an observed fixed task-band minimum");
        var band=new Rectangle(70,1140,762,60); var taskList=new Rectangle(72,1140,760,60);
        int needed=TaskButtonsNeededRight(band,taskList,new List<Rectangle>{new Rectangle(72,1140,64,60),new Rectangle(136,1140,64,60)});
        Check(needed==202 && BarWidthBudget(384,1920,1968,832,needed)==966,"Elastic task-band allocation must not consume restore headroom");
        Check(IsTaskButtonRole(0x2b) && IsTaskButtonRole(0x39) && IsTaskButtonRole(0x38) && IsTaskButtonRole(0x0c) && !IsTaskButtonRole(0x16),"Grouped app buttons must count toward task-band need");
        bool missing; int buttonWidth;
        var trayRow=new Rectangle(0,1140,1920,60);
        var partial=new List<Rectangle> { new Rectangle(1000,1146,48,48), Rectangle.Empty, new Rectangle(1048,1146,48,48), new Rectangle(0,900,48,48) };
        var room=SpacerRoom(partial,trayRow,out buttonWidth,out missing);
        Check(missing && buttonWidth==48 && room==new Rectangle(1000,1146,96,48),"Missing/overflow spacers must preserve usable room");
        partial.Add(new Rectangle(1300,1146,48,48));
        room=SpacerRoom(partial,trayRow,out buttonWidth,out missing);
        Check(room.Width==96 && missing,"Never cover unrelated icons between separated spacers");
        partial=new List<Rectangle> { new Rectangle(1048,1146,48,48), new Rectangle(1000,1146,48,48) };
        room=SpacerRoom(partial,trayRow,out buttonWidth,out missing);
        Check(!missing && room.Width==96,"Complete spacer room regardless of enumeration order");
        string state=Path.Combine(dir,"test-bar-state.json");
        Check(SaveSpacerCount(17,"144x1920",0,state) && ReadSpacerCount("144x1920",state)==17,"Geometry count create/read");
        Check(SaveSpacerCount(18,"144x1920",0,state) && ReadSpacerCount("144x1920",state)==18 && !File.Exists(state+".tmp"),"Atomic geometry count replace/read");
        Check(SaveSpacerCount(16,"96x1920",0,state) && ReadSpacerCount("144x1920",state)==18 && ReadSpacerCount("96x1920",state)==16,"Preserve both geometries");
        string normalState=File.ReadAllText(state);
        Check(!SaveSpacerCount(14,"144x1920",1,state) && File.ReadAllText(state)==normalState,"Reduced count must never be saved");
        File.WriteAllText(state,"{\"spacers\":15}"); Check(ReadSpacerCount("144x1920",state)==0,"Valid legacy count is no state");
        Check(SaveSpacerCount(18,"144x1920",0,state) && !File.ReadAllText(state).Contains("spacers"),"Legacy key removed when migrating");
        File.WriteAllText(state,"{\"144x1920\":31}"); Check(ReadSpacerCount("144x1920",state)==0,"Reject invalid saved spacer count");
        File.WriteAllText(state,"broken"); Check(ReadSpacerCount("144x1920",state)==0,"Ignore corrupt state");
        bigMode=true;
        var hidden=NewSlot(Strings.T("slot.cpu"),DrawSys(24,false,0),(o,e)=>{});
        try { Check(!hidden.Ni.Visible,"Big-mode slots must be born hidden"); }
        finally { hidden.Ni.Dispose(); bigMode=false; }
        cpu=new Slot { Tip=Strings.T("tip.cpu",42) }; ram=new Slot { Tip=Strings.T("tip.ram",60,"9.6","16.0") }; gpu=new Slot { Tip=Strings.T("tip.gpu",37) };
        using(var bar=new BigBar(true))
        {
            bar.Size=new Size(bar.SpacerCount(48)*48,60);
            using(var bmp=new Bitmap(bar.Width,bar.Height)) bar.DrawToBitmap(bmp,bar.ClientRectangle);
            var hot=typeof(BigBar).GetField("hot",BindingFlags.NonPublic|BindingFlags.Instance);
            var tip=typeof(BigBar).GetMethod("HotTip",BindingFlags.NonPublic|BindingFlags.Instance);
            for(int i=0;i<3;i++) { hot.SetValue(bar,i); Check((string)tip.Invoke(bar,null)==new[]{cpu.Tip,ram.Tip,gpu.Tip}[i],"System-zone tooltips must retain the full poll text"); }
        }
        Console.WriteLine("PASS: partial/overflow spacer recovery geometry, atomic spacer state, hidden startup slots, CPU/RAM/GPU tooltips");
        for(int i=0;i<5;i++) using(var bmp=DrawGpu(24,i))
        {
            Check(bmp.Width==24,"GPU size");
            using(var stream=new MemoryStream()) { bmp.Save(stream,System.Drawing.Imaging.ImageFormat.Png); Check(stream.Length>100,"GPU bitmap"); }
        }
        Check(GpuLevel(-1)==0 && GpuLevel(0)==1 && GpuLevel(25)==1 && GpuLevel(26)==2 && GpuLevel(100)==4,"GPU levels");
        string name=@"Local\fanatic.LayoutTest."+Guid.NewGuid().ToString("N"); IntPtr ev=CreateLayoutEvent(name), other=OpenEventW(LayoutAccess,false,name);
        Check(ev!=IntPtr.Zero && other!=IntPtr.Zero,"Shared event ACL/open");
        try { Check(SetEvent(other) && WaitForSingleObject(ev,0)==0 && WaitForSingleObject(ev,0)==258,"Event set/wait/auto-reset"); }
        finally { CloseHandle(other); CloseHandle(ev); }
        Check(IsGeometryMessage(0x007e) && IsGeometryMessage(0x02e0) && IsGeometryMessage(0x001a),"All display/scale/settings signals");
        var worker=typeof(FanaticBar).GetMethod("PromoteOwnTrayIconsWorker",BindingFlags.NonPublic|BindingFlags.Static);
        Check(Attribute.IsDefined(worker,typeof(System.Runtime.ExceptionServices.HandleProcessCorruptedStateExceptionsAttribute)) && Attribute.IsDefined(worker,typeof(System.Security.SecurityCriticalAttribute)),"Corrupted-state handling on actual thread entry point");
        PromotionFailed(new AccessViolationException("simulated; no COM calls"),true);
        Check(Interlocked.Read(ref promotionNotBefore)>DateTime.UtcNow.AddSeconds(59).Ticks,"Corrupted-state failure backs off 60 seconds");
        Interlocked.Exchange(ref promotionNotBefore,0); lastTrayError=0;
        var collector = new TrayCollector();
        IntPtr exeText = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUni("test.exe"), tipText = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUni("test tip");
        try
        {
            var item = new NOTIFYITEM { exePtr=exeText, tipPtr=tipText, icon=(IntPtr)1234, id=7201, pref=2 };
            collector.Notify(0,ref item);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(exeText); System.Runtime.InteropServices.Marshal.FreeCoTaskMem(tipText); }
        var snapshot = collector.Snapshot();
        Check(collector.Fault==null && snapshot.Length==1 && snapshot[0].Exe=="test.exe" && snapshot[0].Tip=="test tip", "Callback strings must survive release of borrowed native storage");
        var another = new NOTIFYITEM { id=7202 }; collector.Notify(0,ref another);
        Check(snapshot.Length==1 && collector.Snapshot().Length==2, "Iteration snapshot must not grow on COM callbacks");
        Console.WriteLine("PASS: protected/ordinary gap floors at 48/60/66/72/90px, per-geometry state, 384px transient restore without spare button, geometry reset, promotion backoff, GPU levels, shared event ACL");
    }
}
