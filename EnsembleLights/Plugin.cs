using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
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
        private readonly Show show = new Show(), calmShow = new Show();
        // What the lights and the rig map display.
        private Show Lit { get { return preferences.CalmMode ? calmShow : show; } }
        private bool warned;
        private readonly Router router = new Router();
        private readonly Cue cue = new Cue();
        private Vector3 center;
        private float yaw;
        private uint territory;
        private bool placed;
        private readonly HashSet<ulong> ids = new HashSet<ulong>();
        private readonly Preferences preferences;
        private readonly string settingsPath;
        private bool dirty;
        private long savedAt;
        private string notice;

        private bool testing, motionPaused;
        private Snapshot hostSample;
        private readonly ICondition condition;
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

        public Plugin(IDalamudPluginInterface api, ICommandManager commands, IPartyList party, IGameGui gui, IObjectTable objects, IClientState client, IGameConfig gameConfig, IFramework framework, IGameInteropProvider interop, ICondition condition) {
            this.condition=condition; this.gameConfig=gameConfig; this.framework=framework; listener=new PerformanceListener(interop);
            this.objects=objects; this.client=client; this.gui=gui; view=new StageView(); rig=new StageRig(view);
            this.api = api; this.commands = commands; this.party = party;
            settingsPath = Path.Combine(api.ConfigDirectory.FullName, "routing.json");
            try { preferences = JsonConvert.DeserializeObject<Preferences>(File.ReadAllText(settingsPath)) ?? new Preferences(); }
            catch { preferences = new Preferences(); }
            preferences.Migrate();
            shown = preferences.CurrentLook();
            connection = new Connection(() => api.InstalledPlugins.FirstOrDefault(p => p.InternalName == "ZuneBard" && p.IsLoaded));
            commands.AddHandler("/elights", new CommandInfo(Command) { HelpMessage = "Open ensemble lights. " + Help });
            window = new MainWindow(this); windows.AddWindow(window);
            // The rig is part of the scene, not the HUD: keep drawing when the UI is hidden (Scroll Lock), in cutscenes and in gpose.
            api.UiBuilder.DisableUserUiHide = true; api.UiBuilder.DisableCutsceneUiHide = true; api.UiBuilder.DisableGposeUiHide = true;
            framework.Update += CalibrationUpdate;
            api.UiBuilder.Draw += Draw;
            api.UiBuilder.OpenMainUi += OpenMonitor;
        }
        private void OpenMonitor() { Reveal(); userOpened = true; }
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
            Reveal(); userOpened = true;
            args = args.Trim().ToLowerInvariant();
            if (args.Length == 0) return;
            var words = args.Split(new[]{' '}, StringSplitOptions.RemoveEmptyEntries);
            int channel;
            try {
                if (args == "place") { Place(false); return; }
                if (args == "test") { Test(!testing); return; }
                if (args == "turn") { Turn(); return; }
                if (args == "auto") { preferences.AutoLook = preferences.AutoFormation = preferences.AutoBars = true; notice = "Auto show: shapes, bar moves and colours follow the music."; }
                else if (args == "hide" || args == "show") { if (watching) preferences.AudienceMode = args == "show"; else preferences.RigEnabled = args == "show"; }
                else if (words.Length == 2 && words[0]=="size") {
                    float size;
                    if (!float.TryParse(words[1],NumberStyles.Float,CultureInfo.InvariantCulture,out size) || !(size>=.3f && size<=2.5f)) throw new ArgumentException("Use /elights size 0.3 through 2.5.");
                    if (watching) preferences.Watch.Size=size; else preferences.Size=size;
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
            float k = 1 - (float)Math.Exp(-seconds / (preferences.CalmMode ? 2.5f : .25f));
            shown.Notes = Vector3.Lerp(shown.Notes, target.Notes, k); shown.Wash = Vector3.Lerp(shown.Wash, target.Wash, k);
            shown.Bars = Vector3.Lerp(shown.Bars, target.Bars, k); shown.Spots = Vector3.Lerp(shown.Spots, target.Spots, k);
            shown.Flash = Vector3.Lerp(shown.Flash, target.Flash, k); shown.ByNote = target.ByNote; shown.Name = target.Name;
            return shown;
        }

        // ---- Which client runs the lights ----
        // Every client in a multibox loads the plugin, but only the host draws the rig and opens the monitor.
        private bool host = true, watching, monitorShown, userOpened;
        private readonly List<ulong> memberIds = new List<ulong>();
        private readonly Preferences watchShow = new Preferences();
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
            bool band = api.InstalledPlugins.Any(p => p.InternalName == "ZuneBard" && p.IsLoaded);
            string mode;
            watching = preferences.Modes != null && preferences.Modes.TryGetValue(localName, out mode) ? mode == "watch" : !band;
            members.Clear(); memberIds.Clear();
            for (int i = 0; i < party.Length; i++) { var m = party[i]; if (m != null) { members.Add(m.Name.TextValue); memberIds.Add((ulong)m.ContentId); } }
            string leader = "";
            if (party.Length > 0 && party.PartyLeaderIndex < party.Length) { var m = party[(int)party.PartyLeaderIndex]; if (m != null) leader = m.Name.TextValue; }
            if (members.Count == 0) leader = CrossWorldParty();
            string wanted = preferences.Host ?? "";
            if (wanted == "*") { hostName = localName; host = true; }
            // A chosen character is the only one that draws, whatever the party looks like at the moment.
            else if (wanted.Length > 0) { hostName = wanted; host = wanted == localName; }
            // Party leader by default, or this client when it is alone.
            else { hostName = leader.Length > 0 ? leader : localName; host = leader.Length == 0 || leader == localName; }
        }
        // The normal party list is empty in a cross-world party.
        private unsafe string CrossWorldParty() {
            string leader = "";
            var proxy = InfoProxyCrossRealm.Instance();
            if (proxy == null || !InfoProxyCrossRealm.IsCrossRealmParty() || proxy->LocalPlayerGroupIndex >= proxy->CrossRealmGroups.Length) return leader;
            var group = proxy->CrossRealmGroups[proxy->LocalPlayerGroupIndex];
            for (int i = 0; i < group.GroupMemberCount && i < group.GroupMembers.Length; i++) {
                var m = group.GroupMembers[i];
                members.Add(m.NameString); memberIds.Add(m.ContentId);
                if (m.IsPartyLeader) leader = m.NameString;
            }
            return leader;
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
        // ---- Audience calibration ----
        private AudienceCalibration audienceCalibration;
        private string audienceRestore;
        private long audienceRetryAt;
        private void ToggleAudienceCalibration() {
            if (audienceCalibration != null) { EndAudienceCalibration("Stopped."); return; }
            if (testing) Test(false);
            try { audienceCalibration = new AudienceCalibration(gameConfig); notice = null; } catch (Exception e) { notice = e.Message; }
        }
        private void EndAudienceCalibration(string message) {
            if (audienceCalibration == null) return;
            try { audienceCalibration.Dispose(); }
            catch (Exception e) { audienceRestore = message; audienceRetryAt = Environment.TickCount64 + 500; notice = e.Message; return; }
            audienceRestore = null; audienceCalibration = null; notice = message;
        }
        private void AudienceCalibrationUpdate() {
            if (audienceCalibration == null) return;
            if (audienceRestore != null) { if (Environment.TickCount64 >= audienceRetryAt) EndAudienceCalibration(audienceRestore); return; }
            try {
                if (!watching || objects.LocalPlayer == null) { EndAudienceCalibration("Stopped."); return; }
                int? delay = audienceCalibration.Tick(audience);
                if (!delay.HasValue) return;
                preferences.AudienceOffsetMs = delay.Value; preferences.AudienceCalibrated = true;
                EndAudienceCalibration("Done. The lights are timed to the music you hear.");
                Save();
            } catch (Exception e) { EndAudienceCalibration(e.Message); }
        }

        private void CalibrationUpdate(IFramework f) {
            AudienceCalibrationUpdate();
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
            CheckHost();
            if(!watching && !host){
                // Another client runs the band's lights: draw nothing. /elights here still opens the window.
                if((!open || userOpened) && !gui.GameUiHidden) windows.Draw();
                return;
            }
            // Watching: the lights follow the notes this game receives from a band nearby.
            bool listening = watching && preferences.AudienceMode
                && audience.Update(listener, objects, Environment.TickCount64, preferences.AudienceOffsetMs, player==null ? 0u : player.EntityId);
            // The window opens by itself only if asked to; an audience member also sees it once, the first time.
            if(!monitorShown && player!=null){ monitorShown=true; if(preferences.ShowOnStartup) open=true; }
            if(watching && !preferences.Welcomed && player!=null){ preferences.Welcomed=true; Changed(); open=true; }
            // Nothing is drawn until the flashing lights warning has been answered.
            if(!preferences.FlashWarningAnswered && !warned && player!=null){ warned=true; Reveal(); }
            bool wanted = preferences.FlashWarningAnswered && (watching ? preferences.AudienceMode || testing : preferences.RigEnabled);
            if(!wanted && !open){ if(!gui.GameUiHidden) windows.Draw(); return; }
            hostSample = s;
            if(player==null || territory!=client.TerritoryType)placed=false;
            ids.Clear();
            foreach(var id in memberIds)ids.Add(id);
            double raw=connection.Clock(s);
            object liveKey; Part[] liveParts; string liveSong;
            double clock=Delayed(s, raw, out liveKey, out liveParts, out liveSong);
            if(listening){
                liveKey=audience.Key; liveParts=audience.Parts; liveSong=null; clock=audience.Clock; raw=clock;
                ids.Clear(); foreach(var id in audience.Party) ids.Add(id);
                placed=player!=null && audience.Center!=Vector3.Zero;
                if(placed){ center=audience.Center; yaw=audience.Yaw; territory=client.TerritoryType; }
            } else if(watching){
                liveKey=null; liveParts=new Part[0]; liveSong=null; clock=raw=-1;
                if(!testing)placed=false;
            }
            // Real playback always wins over the test pattern.
            bool demoActive=testing && !listening && raw<0 && clock<0;
            if(wanted && !placed && player!=null){
                if(!watching){ if(s.Parts.Length>0 || demoActive)Place(true); }
                // A preview for the audience stands in front of the viewer, facing them.
                else if(demoActive){
                    float r=player.Rotation; center=player.Position+new Vector3((float)Math.Sin(r),0,(float)Math.Cos(r))*12;
                    yaw=r+(float)Math.PI; territory=client.TerritoryType; placed=true;
                }
            }
            object key = demoActive ? demoKey : liveKey;
            parts = demoActive ? demo : liveParts;
            activeParty = demoActive ? demoParty : ids;
            songClock = demoActive ? demoClock.Elapsed.TotalMilliseconds % Show.DemoLengthMs : clock;
            song = demoActive ? "Test pattern" : liveSong;
            status = demoActive ? "Playing" : listening ? "Watching " + audience.Performers + (audience.Performers==1 ? " performer" : " performers") : s.Status;

            var started=Stopwatch.GetTimestamp();
            // The audience always gets the automatic show; the band's controls do not apply to it.
            var p=watching ? watchShow : preferences; var options=watching ? preferences.Watch : preferences.Stage;
            router.Update(listening ? audience.RoutingKey : key, song, parts, p);
            // With fewer rows, every octave shares the rows that are left so no note goes missing.
            show.AllOctaves = p.AllOctaves || options.Rows<Design.Rows; show.UnisonMin = p.UnisonParts; show.IgnorePulse = p.IgnorePulse;
            show.Update(key, parts, router.Targets, activeParty, songClock);
            calmShow.Soften(show, seconds);
            cue.Look = Blend(p.AutoLook ? Design.Looks[show.AutoLook] : p.CurrentLook(), seconds);
            cue.Formation = p.AutoFormation ? show.AutoFormation : (Formation)p.Formation;
            cue.BarMode = p.AutoBars ? show.AutoBarMode : (BarMode)p.BarMode;
            cue.MotionPaused = motionPaused && !watching; cue.VerticalWave = p.VerticalWave;
            cue.TrussSpeed = Math.Max(.1f, Math.Min(4, p.TrussSpeed));
            cue.Rows = options.Rows; cue.Height = options.Height; cue.Trusses = options.Trusses; cue.HideUnlit = options.HideUnlit;
            cue.Disabled = p.Disabled; cue.Brightness = watching ? options.Brightness : p.Brightness; cue.Reach = p.Reach;
            cue.Calm = preferences.CalmMode;
            if(cue.Calm){
                cue.Brightness = Math.Min(cue.Brightness, 1.3f)*.6f; cue.TrussSpeed = Math.Min(cue.TrussSpeed, 1)*.2f;
                if(cue.BarMode==BarMode.Spin) cue.BarMode=BarMode.Sheet;
            }
            bool drawn=false;
            if(wanted && placed && player!=null && Vector3.DistanceSquared(center,player.Position)<3600){
                // The game hides its UI with Scroll Lock, in group pose and in cutscenes.
                bool uiShown=!gui.GameUiHidden && !client.IsGPosing && !condition[ConditionFlag.OccupiedInCutSceneEvent] && !condition[ConditionFlag.WatchingCutscene] && !condition[ConditionFlag.WatchingCutscene78];
                view.Begin(center,yaw,watching ? options.Size : preferences.Size,uiShown);
                try{ rig.Draw(Lit,cue,cue.Calm ? Math.Max(0,songClock) : songClock,seconds); }finally{ view.End(); }
                drawn=true; faces=rig.Faces;
            }
            double ms=(Stopwatch.GetTimestamp()-started)*1000.0/Stopwatch.Frequency;
            cost=cost<=0?ms:cost*.95+ms*.05;
            if(!drawn)faces=0;
            // The monitor is UI: it still hides with the game UI.
            if(!gui.GameUiHidden) windows.Draw();
        }
        private readonly PerformanceListener listener;
        private readonly Audience audience = new Audience();
        public void Dispose() {
            listener.Dispose();
            framework.Update -= CalibrationUpdate;
            EndCalibration("Calibration ended."); EndAudienceCalibration("Stopped.");
            if (dirty) Save();
            api.UiBuilder.Draw -= Draw;
            api.UiBuilder.OpenMainUi -= OpenMonitor;
            commands.RemoveHandler("/elights"); windows.RemoveAllWindows(); view.Dispose();
        }
    }
}
