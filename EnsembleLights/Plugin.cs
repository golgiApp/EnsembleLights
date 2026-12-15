using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;

namespace EnsembleLights {
    public sealed partial class Plugin : IDalamudPlugin {
        private const string Help = "Use /elights place, turn, test, auto, show, hide, size <scale>, or map <channel> <notes|wash|bars|spots|flash|none>.";
        private readonly IDalamudPluginInterface api;
        private readonly ICommandManager commands;
        private readonly IPartyList party;
        private readonly Connection connection;
        private readonly IObjectTable objects;
        private readonly IClientState client;
        private readonly IGameGui gui;
        private readonly StageView view;
        private readonly StageRig rig;
        private readonly Show show = new Show();
        private readonly Router router = new Router();
        private readonly Cue cue = new Cue();
        private Vector3 center;
        private float yaw;
        private uint territory;
        private bool placed;
        private readonly HashSet<ulong> ids = new HashSet<ulong>();
        private readonly Preferences preferences;
        private readonly string settingsPath;
        private bool open, dirty;
        private long savedAt;
        private string notice;

        private bool testing, motionPaused;
        private Snapshot hostSample;
        private readonly IGameConfig gameConfig;
        private readonly IFramework framework;
        private HostCalibration calibration;
        private string restoreMessage;
        private long retryRestoreAt;
        private Part[] demo;
        private readonly object demoKey = new object();
        private readonly HashSet<ulong> demoParty = new HashSet<ulong> { 0 };
        private readonly Stopwatch demoClock = new Stopwatch();
        private readonly Stopwatch frame = Stopwatch.StartNew();
        private double cost, fps; private int faces;
        private readonly Look shown;

        // What the current frame is showing, shared with the monitor.
        private Part[] parts = new Part[0];
        private HashSet<ulong> activeParty = new HashSet<ulong>();
        private double songClock = -1;
        private string song, status;

        public Plugin(IDalamudPluginInterface api, ICommandManager commands, IPartyList party, IGameGui gui, IObjectTable objects, IClientState client, IGameConfig gameConfig, IFramework framework, IGameInteropProvider interop) {
            this.gameConfig=gameConfig; this.framework=framework; listener=new PerformanceListener(interop);
            this.objects=objects; this.client=client; this.gui=gui; view=new StageView(api); rig=new StageRig(view);
            this.api = api; this.commands = commands; this.party = party;
            settingsPath = Path.Combine(api.ConfigDirectory.FullName, "routing.json");
            try { preferences = JsonConvert.DeserializeObject<Preferences>(File.ReadAllText(settingsPath)) ?? new Preferences(); }
            catch { preferences = new Preferences(); }
            preferences.Migrate();
            shown = preferences.CurrentLook();
            connection = new Connection(() => api.InstalledPlugins.FirstOrDefault(p => p.InternalName == "ZuneBard" && p.IsLoaded));
            commands.AddHandler("/elights", new CommandInfo(Command) { HelpMessage = "Open ensemble lights. " + Help });
            // The rig is part of the scene, not the HUD: keep drawing when the UI is hidden (Scroll Lock), in cutscenes and in gpose.
            api.UiBuilder.DisableUserUiHide = true; api.UiBuilder.DisableCutsceneUiHide = true; api.UiBuilder.DisableGposeUiHide = true;
            framework.Update += CalibrationUpdate;
            api.UiBuilder.Draw += Draw;
            api.UiBuilder.OpenMainUi += OpenMonitor;
        }
        private void OpenMonitor() { open = true; userOpened = true; }
        private void Changed() { dirty = true; }
        private void Save() {
            try { Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)); File.WriteAllText(settingsPath,JsonConvert.SerializeObject(preferences)); dirty = false; }
            catch (Exception e) { notice = "Could not save settings: " + e.Message; }
        }
        private static Target ParseTarget(string word) {
            int n;
            if (int.TryParse(word, out n) && n >= 1 && n <= 5) return Design.Targets[n - 1];
            if (word == "none") return Target.None;
            for (int i = 0; i < 5; i++) if (string.Equals(Design.TargetNames[i], word, StringComparison.OrdinalIgnoreCase)) return Design.Targets[i];
            throw new ArgumentException("Targets are notes, wash, bars, spots, flash or none.");
        }
        private void Command(string command, string args) {
            open = true; userOpened = true;
            args = args.Trim().ToLowerInvariant();
            if (args.Length == 0) return;
            var words = args.Split(new[]{' '}, StringSplitOptions.RemoveEmptyEntries);
            int channel;
            try {
                if (args == "place") { Place(false); return; }
                if (args == "test") { Test(!testing); return; }
                if (args == "turn") { Turn(); return; }
                if (args == "auto") { preferences.AutoLook = preferences.AutoFormation = preferences.AutoBars = true; notice = "Auto show: shapes, bar moves and colours follow the music."; }
                else if (args == "hide") preferences.RigEnabled = false;
                else if (args == "show") preferences.RigEnabled = true;
                else if (words.Length == 2 && words[0]=="size") {
                    float size;
                    if (!float.TryParse(words[1],NumberStyles.Float,CultureInfo.InvariantCulture,out size) || !(size>=.3f && size<=2.5f)) throw new ArgumentException("Use /elights size 0.3 through 2.5.");
                    preferences.Size=size;
                } else if (words.Length >= 3 && words[0] == "map" && int.TryParse(words[1], out channel) && channel >= 1 && channel <= 16) {
                    var t = Target.None;
                    for (int i = 2; i < words.Length; i++) t |= ParseTarget(words[i]);
                    if (t == Target.None) preferences.Channels.Remove(channel); else preferences.Channels[channel] = (int)t;
                    notice = "Channel " + channel + (t == Target.None ? " follows the auto show again." : " drives " + Describe(t) + " in every song.");
                } else { notice = Help; return; }
                Save();
            } catch (Exception e) { notice = e.Message; }
        }
        private static string Describe(Target t) {
            var names = new List<string>();
            for (int i = 0; i < 5; i++) if ((t & Design.Targets[i]) != 0) names.Add(Design.TargetNames[i]);
            return names.Count == 0 ? "nothing" : string.Join(" + ", names);
        }
        private void Test(bool on) {
            testing = on;
            if (on) { if (demo == null) demo = Show.DemoParts(); demoClock.Restart(); notice = "Test pattern running. MidiBard playback takes over when the band starts."; }
            else { demoClock.Reset(); notice = null; }
        }
        private void Turn() {
            preferences.Flip = !preferences.Flip;
            yaw += (float)Math.PI;
            Save();
            notice = "Rig turned around. Automatic placement will " + (preferences.Flip ? "face away from" : "follow") + " the controller's facing.";
        }

        private void Place(bool automatic) {
            var player=objects.LocalPlayer;
            if(player==null) return;
            center=player.Position; yaw=player.Rotation; territory=client.TerritoryType; placed=true;
            if(automatic){
                if(preferences.Flip) yaw+=(float)Math.PI;
                Vector3 sum=Vector3.Zero; int count=0;
                for(int i=0;i<party.Length;i++){
                    var m=party[i];
                    if(m==null || m.GameObject==null || Vector3.DistanceSquared(m.GameObject.Position,center)>144)continue;
                    sum+=m.GameObject.Position;count++;
                }
                if(count>0){var average=sum/count;center.X=average.X;center.Z=average.Z;}
            }
        }

        // Colours crossfade toward the chosen look over about half a second.
        private Look Blend(Look target, float seconds) {
            float k = 1 - (float)Math.Exp(-seconds / .25f);
            shown.Notes = Vector3.Lerp(shown.Notes, target.Notes, k); shown.Wash = Vector3.Lerp(shown.Wash, target.Wash, k);
            shown.Bars = Vector3.Lerp(shown.Bars, target.Bars, k); shown.Spots = Vector3.Lerp(shown.Spots, target.Spots, k);
            shown.Flash = Vector3.Lerp(shown.Flash, target.Flash, k); shown.ByNote = target.ByNote; shown.Name = target.Name;
            return shown;
        }

        // ---- Which client runs the lights ----
        // Every client in a multibox loads the plugin, but only the host draws the rig and opens the monitor.
        private bool host = true, monitorShown, userOpened;
        private string hostName = "", localName = "";
        private long nextHostCheck, settingsStamp;
        private readonly List<string> members = new List<string>();
        private void CheckHost() {
            long now = Environment.TickCount64;
            if (now < nextHostCheck) return;
            nextHostCheck = now + 500;
            // Pick up a host chosen on another client (all clients share one settings file).
            if (!dirty) {
                try {
                    long stamp = File.Exists(settingsPath) ? File.GetLastWriteTimeUtc(settingsPath).Ticks : 0;
                    if (settingsStamp == 0) settingsStamp = stamp;
                    else if (stamp != settingsStamp) {
                        settingsStamp = stamp;
                        JsonConvert.PopulateObject(File.ReadAllText(settingsPath), preferences, new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
                    }
                } catch { }
            }
            var player = objects.LocalPlayer;
            localName = player == null ? "" : player.Name.TextValue;
            members.Clear();
            for (int i = 0; i < party.Length; i++) { var m = party[i]; if (m != null) members.Add(m.Name.TextValue); }
            string leader = "";
            if (party.Length > 0 && party.PartyLeaderIndex < party.Length) { var m = party[(int)party.PartyLeaderIndex]; if (m != null) leader = m.Name.TextValue; }
            string wanted = preferences.Host ?? "";
            if (wanted == "*") { hostName = localName; host = true; }
            else if (wanted.Length > 0 && members.Contains(wanted)) { hostName = wanted; host = wanted == localName; }
            // Party leader by default; solo, or the chosen member has left, the leader (or this client) hosts.
            else { hostName = leader.Length > 0 ? leader : localName; host = party.Length == 0 || leader.Length == 0 || leader == localName; }
        }

        // ---- Lights follow the heard sound, not MidiBard's early note schedule ----
        private readonly HostDelay hostDelay = new HostDelay();
        private double Delayed(Snapshot s, double raw, out object key, out Part[] partsNow, out string songNow) {
            Snapshot source;
            double position = hostDelay.Read(Environment.TickCount64, s, raw, preferences.LightDelayMs, out source);
            key = source.Key; partsNow = source.Parts; songNow = source.Song;
            return position;
        }

        private void ToggleCalibration() {
            if(calibration!=null){EndCalibration("Calibration cancelled.");return;}
            try {calibration=new HostCalibration(gameConfig,hostSample);notice=null;}
            catch(Exception e){notice=e.Message;}
        }
        private void EndCalibration(string message) {
            if(calibration==null)return;
            try {calibration.Dispose();}
            catch(Exception e){restoreMessage=message;retryRestoreAt=Environment.TickCount64+500;notice=e.Message;return;}
            restoreMessage=null;calibration=null;notice=message;
        }
        private void CalibrationUpdate(IFramework f) {
            if(calibration==null)return;
            if(restoreMessage!=null){
                if(Environment.TickCount64>=retryRestoreAt)EndCalibration(restoreMessage);
                return;
            }
            try {
                CheckHost();
                if(!host || objects.LocalPlayer==null){EndCalibration("Host or login changed.");return;}
                var snapshot=connection.Read();
                int? result=calibration.Tick(snapshot,connection.Clock(snapshot),ids);
                if(result.HasValue){
                    preferences.LightDelayMs=result.Value;preferences.AudioCalibrated=true;
                    EndCalibration("Calibration measured "+result.Value+" ms. The delay applies to future songs.");
                    Save();
                }
            }catch(Exception e){EndCalibration(e.Message+" Previous delay retained.");}
        }

        private void CalibrateHost() {
            if (hostSample == null || hostSample.Clock < 0) { notice = "Start the ensemble and click on its first audible note."; return; }
            double first = hostSample.Parts.Where(p => p.Active(ids)).SelectMany(p => p.Lanes)
                .Where(l => l.Onsets.Length > 0).Select(l => l.Onsets[0]).DefaultIfEmpty(double.NaN).Min();
            double offset = connection.Clock(hostSample) - first;
            if (!(offset >= 0 && offset <= HostDelay.MaxMs)) { notice = "Restart the song and click on the first audible ensemble note."; return; }
            preferences.LightDelayMs = (float)Math.Round(offset / 10) * 10;
            Changed(); notice = "Host delay estimated from your tap. Fine-tune against a sharp attack.";
        }

        private void Draw() {
            float seconds=(float)frame.Elapsed.TotalSeconds; frame.Restart();
            if(seconds>0)fps=fps<=0?1/seconds:fps*.95+.05/seconds;
            if(dirty && Environment.TickCount64-savedAt>1000){ savedAt=Environment.TickCount64; Save(); settingsStamp=0; }
            var s=connection.Read();
            var player=objects.LocalPlayer;
            // Audience mode: near a band this client is not part of, the lights follow the notes this game receives.
            bool listening = preferences.AudienceMode && !testing && s.Parts.Length==0
                && audience.Update(listener, objects, Environment.TickCount64, preferences.AudienceOffsetMs, player==null ? 0u : player.EntityId);
            if(!listening){
                CheckHost();
                if(!host){
                    // Not the light host: stay out of the way. /elights here still opens the monitor to change the host.
                    if(open && userOpened && !gui.GameUiHidden) Monitor();
                    return;
                }
                // Only band clients (MidiBard installed) open the operator window by themselves.
                if(!monitorShown){ monitorShown=true; if(api.InstalledPlugins.Any(p => p.InternalName == "ZuneBard" && p.IsLoaded)) open=true; }
            }
            if(!preferences.RigEnabled && !open)return;
            hostSample = s;
            if(player==null || territory!=client.TerritoryType)placed=false;
            ids.Clear();
            for(int i=0;i<party.Length;i++){var member=party[i];if(member!=null)ids.Add((ulong)member.ContentId);}
            double raw=connection.Clock(s);
            object liveKey; Part[] liveParts; string liveSong;
            double clock=Delayed(s, raw, out liveKey, out liveParts, out liveSong);
            if(listening){
                liveKey=audience.Key; liveParts=audience.Parts; liveSong=null; clock=audience.Clock; raw=clock;
                ids.Clear(); foreach(var id in audience.Party) ids.Add(id);
                if(player!=null && (!placed || audience.Moved)){ center=audience.Center; yaw=audience.Yaw; territory=client.TerritoryType; placed=true; }
            }
            // Real playback always wins over the test pattern.
            bool demoActive=testing && raw<0 && clock<0;
            if(preferences.RigEnabled && !placed && player!=null && (s.Parts.Length>0 || demoActive))Place(true);
            object key = demoActive ? demoKey : liveKey;
            parts = demoActive ? demo : liveParts;
            activeParty = demoActive ? demoParty : ids;
            songClock = demoActive ? demoClock.Elapsed.TotalMilliseconds % Show.DemoLengthMs : clock;
            song = demoActive ? "Test pattern" : liveSong;
            status = demoActive ? "Playing" : listening ? "Listening to " + audience.Performers + " performers" : s.Status;

            var started=Stopwatch.GetTimestamp();
            router.Update(listening ? audience.RoutingKey : key, song, parts, preferences);
            show.AllOctaves = preferences.AllOctaves; show.UnisonMin = preferences.UnisonParts; show.IgnorePulse = preferences.IgnorePulse;
            show.Update(key, parts, router.Targets, activeParty, songClock);
            cue.Look = Blend(preferences.AutoLook ? Design.Looks[show.AutoLook] : preferences.CurrentLook(), seconds);
            cue.Formation = preferences.AutoFormation ? show.AutoFormation : (Formation)preferences.Formation;
            cue.BarMode = preferences.AutoBars ? show.AutoBarMode : (BarMode)preferences.BarMode;
            cue.MotionPaused = motionPaused; cue.VerticalWave = preferences.VerticalWave;
            cue.TrussSpeed = Math.Max(.1f, Math.Min(4, preferences.TrussSpeed));
            cue.Disabled = preferences.Disabled; cue.Brightness = preferences.Brightness; cue.Reach = preferences.Reach;
            bool drawn=false;
            if(preferences.RigEnabled && placed && player!=null && Vector3.DistanceSquared(center,player.Position)<3600){
                view.Begin(center,yaw,preferences.Size);
                try{ rig.Draw(show,cue,songClock,seconds); }finally{ view.End(); }
                drawn=true; faces=rig.Faces;
            }
            double ms=(Stopwatch.GetTimestamp()-started)*1000.0/Stopwatch.Frequency;
            cost=cost<=0?ms:cost*.95+ms*.05;
            if(!drawn)faces=0;
            // The monitor is UI: it still hides with the game UI.
            if(open && !gui.GameUiHidden) Monitor();
        }
        private readonly PerformanceListener listener;
        private readonly Audience audience = new Audience();
        public void Dispose() {
            listener.Dispose();
            framework.Update -= CalibrationUpdate;
            EndCalibration("Calibration ended.");
            if (dirty) Save();
            api.UiBuilder.Draw -= Draw;
            api.UiBuilder.OpenMainUi -= OpenMonitor;
            commands.RemoveHandler("/elights"); view.Dispose();
        }
    }
}
