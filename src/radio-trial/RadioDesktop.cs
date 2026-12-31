using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Foundation;

internal static class RadioDesktop {
    const int Magic=0x53505231;
    const int Size=416;
    const int TextBytes=192;
    const int TrackOffset=32;
    const int ArtistOffset=224;
    static readonly object logLock=new object();
    static StreamWriter log;

    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

    static void Note(string message) {
        lock(logLock) {
            if(log!=null)log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff")+" "+message);
        }
    }

    static int StationState(MemoryMappedViewAccessor view, ulong now) {
        ulong tick = view.ReadUInt64(8);
        return tick != 0 && tick <= now && now - tick < 3000 ? view.ReadInt32(4) : 0;
    }

    static void WriteText(MemoryMappedViewAccessor view,int offset,int lengthOffset,string value) {
        var raw=new byte[TextBytes];
        var chars=(value??"").ToCharArray();
        int consumed, bytes;
        bool complete;
        Encoding.UTF8.GetEncoder().Convert(chars,0,chars.Length,raw,0,TextBytes-1,true,
                                           out consumed,out bytes,out complete);
        view.WriteArray(offset,raw,0,bytes+1);
        view.Write(lengthOffset,bytes);
    }

    static void Publish(MemoryMappedViewAccessor view,string title,string artist) {
        int sequence=view.ReadInt32(16);
        view.Write(16,sequence+1);
        Thread.MemoryBarrier();
        WriteText(view,TrackOffset,20,title);
        WriteText(view,ArtistOffset,24,artist);
        Thread.MemoryBarrier();
        view.Write(16,sequence+2);
    }

    static bool Spotify(GlobalSystemMediaTransportControlsSession session) {
        return SpotifyMetadataSource(session.SourceAppUserModelId);
    }

    // SpatialBridge::transport is published by the audio helper.
    const int TransportOffset = 20;
    const int DirectTransport = 2;
    const int ExitPauseOffset = 28;

    static bool ShouldPause(int gameState, int transport, bool stationAudible) {
        return gameState == 2 || (transport == DirectTransport && !stationAudible);
    }

    static bool ResumeOwnedPause(GlobalSystemMediaTransportControlsSessionManager manager,
                                 GlobalSystemMediaTransportControlsSession owner) {
        if (owner == null || !manager.GetSessions().Any(session => Object.Equals(owner, session)) ||
            owner.GetPlaybackInfo().PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
            return false;
        var resume = owner.TryPlayAsync().AsTask();
        bool accepted = resume.Wait(1000) && resume.Result;
        Note(accepted ? "Spotify resumed." : "Spotify resume was not confirmed.");
        return accepted;
    }

    static GlobalSystemMediaTransportControlsSession CurrentSpotify(GlobalSystemMediaTransportControlsSessionManager manager) {
        var foreground = manager.GetCurrentSession();
        return manager.GetSessions().Where(Spotify)
            .OrderByDescending(candidate => SessionPriority(candidate, foreground))
            .ThenByDescending(SessionUpdated).FirstOrDefault();
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
    }

    static bool StartSpotify() {
        using (var helper = Process.GetCurrentProcess()) {
            var candidates = Process.GetProcessesByName("Spotify");
            try {
                if (candidates.Any(process => !process.HasExited && process.SessionId == helper.SessionId)) return false;
            } finally {
                foreach (var process in candidates) process.Dispose();
            }
        }

        string userData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!String.IsNullOrEmpty(userData)) {
            string executable = Path.Combine(userData, "Spotify", "Spotify.exe");
            if (File.Exists(executable)) {
                using (Process.Start(new ProcessStartInfo(executable, "--minimized") {
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Minimized
                })) {}
                return true;
            }
        }

        // Activation is restricted to Spotify's Store package. The helper never runs an arbitrary URI handler.
        var type = Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c"));
        var activation = (IApplicationActivationManager)Activator.CreateInstance(type);
        try {
            uint pid;
            return activation.ActivateApplication("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", null, 0, out pid) >= 0;
        } finally { Marshal.ReleaseComObject(activation); }
    }

    sealed class StationPlayback {
        const int MaxPlayAttempts = 3;
        readonly MemoryMappedViewAccessor spatial;
        ulong deadline, nextAction, acceptedAt, resumeSettlingUntil;
        int playAttempts;
        bool launchChecked, complete;
        Task<bool> playRequest;
        GlobalSystemMediaTransportControlsSession requestedSession, startedSession;

        public StationPlayback(MemoryMappedViewAccessor spatial) {
            this.spatial = spatial;
        }

        public void Reset() {
            deadline = nextAction = 0;
            playAttempts = 0;
            launchChecked = complete = false;
        }

        public void WaitForGameResume() {
            // The accepted resume may reach the player before its Playing status is visible.
            resumeSettlingUntil = GetTickCount64() + 1500;
        }

        void SetExitPausePending(bool pending) {
            if (spatial != null) spatial.Write(ExitPauseOffset, pending ? 1 : 0);
        }

        void ReadPlayResult() {
            if (playRequest == null || !playRequest.IsCompleted) return;
            if (playRequest.Status == TaskStatus.RanToCompletion && playRequest.Result) {
                startedSession = requestedSession;
                acceptedAt = GetTickCount64();
                complete = true;
                Note("Spotify station autoplay accepted.");
            }
            playRequest = null;
            requestedSession = null;
            if (startedSession == null) SetExitPausePending(false);
        }

        public bool RestorePause(GlobalSystemMediaTransportControlsSessionManager manager) {
            try {
                if (playRequest != null) {
                    try { playRequest.Wait(700); }
                    catch (AggregateException) {}
                    ReadPlayResult();
                }
                var session = startedSession;
                if (session == null || !manager.GetSessions().Any(candidate => Object.Equals(candidate, session)))
                    return false;

                // Playback status may still reflect the state before a play request accepted during shutdown.
                var status = session.GetPlaybackInfo().PlaybackStatus;
                while (status != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing &&
                       GetTickCount64() - acceptedAt < 500) {
                    Thread.Sleep(50);
                    status = session.GetPlaybackInfo().PlaybackStatus;
                }
                if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) {
                    var pause = session.TryPauseAsync().AsTask();
                    bool accepted = pause.Wait(1000) && pause.Result;
                    if (accepted) {
                        ulong until = GetTickCount64() + 400;
                        do {
                            status = session.GetPlaybackInfo().PlaybackStatus;
                            if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused) {
                                Note("Spotify paused after station autoplay.");
                                return true;
                            }
                            Thread.Sleep(50);
                        } while (GetTickCount64() < until);
                    }
                    Note("Spotify exit pause was not confirmed.");
                }
                return true;
            } finally {
                SetExitPausePending(false);
            }
        }

        public void Update(int station, bool pausedByGame,
                           GlobalSystemMediaTransportControlsSessionManager manager, ulong now) {
            ReadPlayResult();
            if ((station & 3) != 3 || pausedByGame || complete) return;
            if (deadline == 0) deadline = now + 25000;
            if (now >= deadline) {
                complete = true;
                Note("Spotify station autoplay timed out; Spotify Desktop needs an available playback session.");
                return;
            }
            if (playRequest != null || now < nextAction || now < resumeSettlingUntil) return;

            nextAction = now + 750;
            var session = CurrentSpotify(manager);
            if (session == null) {
                if (deadline - now > 22000) nextAction = now + 200;
                if (!launchChecked) {
                    launchChecked = true;
                    try { if (StartSpotify()) Note("Started Spotify Desktop for the selected station."); }
                    catch (Exception e) { Note("Spotify Desktop launch failed: " + e.GetBaseException().GetType().Name); }
                }
                return;
            }
            var playback = session.GetPlaybackInfo();
            if (playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) {
                complete = true;
                return;
            }
            if (!playback.Controls.IsPlayEnabled || playAttempts >= MaxPlayAttempts) return;
            ++playAttempts;
            SetExitPausePending(true);
            try {
                playRequest = session.TryPlayAsync().AsTask();
                requestedSession = session;
            } catch {
                if (startedSession == null) SetExitPausePending(false);
                throw;
            }
        }
    }

    sealed class PlaybackInput : IDisposable {
        readonly MemoryMappedViewAccessor view;
        int next, previous, forward, backward, seekSerial;
        ulong nextTimeline;
        Task<bool> command;

        public PlaybackInput(int pid) {
            try {
                using(var map=MemoryMappedFile.OpenExisting(@"Local\JaxeRadioControls-"+pid,MemoryMappedFileRights.ReadWrite))
                    view=map.CreateViewAccessor(0,64,MemoryMappedFileAccess.ReadWrite);
            } catch(FileNotFoundException) {}
        }

        public bool Paused { get { return view!=null && view.ReadInt32(0)!=0; } }

        public void Update(GlobalSystemMediaTransportControlsSessionManager manager, bool tuned, ulong now) {
            if (view==null || !tuned || (command!=null && !command.IsCompleted)) return;
            if (command!=null && command.IsFaulted) Note("Spotify transport command failed.");
            command=null;
            int nextRequest=view.ReadInt32(8), previousRequest=view.ReadInt32(12);
            int forwardRequest=view.ReadInt32(16), backwardRequest=view.ReadInt32(20);
            int seekRequest=view.ReadInt32(56);
            bool skip=next!=nextRequest, back=previous!=previousRequest;
            bool ahead=forward!=forwardRequest, rewind=backward!=backwardRequest, seek=seekSerial!=seekRequest;
            next=nextRequest; previous=previousRequest; forward=forwardRequest; backward=backwardRequest;
            seekSerial=seekRequest;
            if (!skip && !back && !ahead && !rewind && !seek && now<nextTimeline) return;
            nextTimeline=now+750;
            var session=CurrentSpotify(manager);
            if (session==null) {
                view.Write(24,0L);
                view.Write(32,0L);
                return;
            }
            var info=session.GetPlaybackInfo();
            var timeline=session.GetTimelineProperties();
            var position=timeline.Position;
            if (info.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) {
                var elapsed=DateTimeOffset.UtcNow-timeline.LastUpdatedTime;
                if (elapsed>=TimeSpan.Zero && elapsed<TimeSpan.FromHours(12)) position+=elapsed;
            }
            var duration=timeline.EndTime;
            position=TimeSpan.FromTicks(Math.Max(0,Math.Min(position.Ticks,duration.Ticks)));
            view.Write(24,(long)position.TotalMilliseconds);
            view.Write(32,(long)Math.Max(0,duration.TotalMilliseconds));
            if (skip && info.Controls.IsNextEnabled) command=session.TrySkipNextAsync().AsTask();
            else if (back && info.Controls.IsPreviousEnabled) command=session.TrySkipPreviousAsync().AsTask();
            else if ((ahead || rewind || seek) && info.Controls.IsPlaybackPositionEnabled && duration>TimeSpan.Zero) {
                long target=seek ? Math.Max(0,Math.Min((long)duration.TotalMilliseconds,view.ReadInt64(48)))*10000
                                 : position.Ticks+TimeSpan.FromSeconds(ahead ? 10 : -10).Ticks;
                command=session.TryChangePlaybackPositionAsync(Math.Max(0,Math.Min(duration.Ticks-1,target))).AsTask();
            }
        }

        public void Dispose() { if(view!=null) view.Dispose(); }
    }

    static void WatchGamePause(MemoryMappedViewAccessor view, MemoryMappedViewAccessor spatial, ManualResetEvent stop, int pid) {
        try {
            EventWaitHandle wake = null;
            try { EventWaitHandle.TryOpenExisting(@"Local\SpotifyRadioStationWake-"+pid, out wake); }
            catch (UnauthorizedAccessException) { Note("Station wake unavailable, using polling."); }
            using(wake)
            using(var input=new PlaybackInput(pid)) WatchPlayback(view,spatial,stop,input,wake);
        } catch(Exception e) { Note("Spotify pause control unavailable: "+e.GetBaseException().Message); }
    }

    static void WatchPlayback(MemoryMappedViewAccessor view, MemoryMappedViewAccessor spatial, ManualResetEvent stop, PlaybackInput input, EventWaitHandle wake) {
        var request=GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
        if(!request.Wait(4000)) { Note("Spotify pause control initialization timed out.");return; }
        var manager=request.Result;
        GlobalSystemMediaTransportControlsSession owner=null;
        Task<bool> pendingPause=null;
        bool blocked=false, sawPaused=false;
        int lastGameState=0, pauseAttempts=0, resumeAttempts=0;
        ulong nextPause=0, pauseStatusDeadline=0, nextResume=0;
        var autoplay = new StationPlayback(spatial);
        try {
            var signals = wake == null ? new WaitHandle[]{stop} : new WaitHandle[]{stop,wake};
            int interval = 0;
            while(WaitHandle.WaitAny(signals, interval) != 0) {
                interval = 100;
                int gameState=view.ReadInt32(28);
                if(gameState!=lastGameState) {
                    Note(gameState==2 ? "Game pause/map opened." :
                         gameState==1 ? "Gameplay active." : "Game pause signal unavailable.");
                    lastGameState=gameState;
                }
                ulong now = GetTickCount64();
                int station = StationState(view, now);
                int transport = spatial == null ? 0 : spatial.ReadInt32(TransportOffset);
                bool block = ShouldPause(gameState, transport, (station & 1) != 0) || input.Paused;
                if ((station & 2) == 0) autoplay.Reset();
                if(block!=blocked) {
                    blocked=block;
                    pauseAttempts=0;
                    nextPause=nextResume=0;
                    resumeAttempts=0;
                }
                try {
                    input.Update(manager,(station & 2)!=0,now);
                    if(pendingPause!=null) {
                        if(!pendingPause.IsCompleted)continue;
                        var completed=pendingPause;
                        pendingPause=null;
                        if(!completed.GetAwaiter().GetResult()) { owner=null;continue; }
                        pauseStatusDeadline=now+1500;
                        Note("Spotify pause accepted.");
                    }

                    if(owner!=null) {
                        if(!manager.GetSessions().Any(candidate => Object.Equals(owner,candidate))) { owner=null;continue; }
                        var status=owner.GetPlaybackInfo().PlaybackStatus;
                        if(status==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused) {
                            sawPaused=true;
                            if (!blocked && resumeAttempts < 3 && now >= nextResume) {
                                ++resumeAttempts;
                                nextResume = now + 750;
                                if (ResumeOwnedPause(manager,owner)) {
                                    autoplay.WaitForGameResume();
                                    owner=null;
                                }
                            }
                        } else if(sawPaused) {
                            owner=null;
                            // Direct mode keeps audible Spotify playback off while the receiver is silent.
                            pauseAttempts = blocked && transport == DirectTransport &&
                                status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? 0 : 3;
                            nextPause = now + 750;
                        } else if(now>=pauseStatusDeadline) {
                            owner=null;
                        }
                        continue;
                    }

                    autoplay.Update(station, blocked, manager, now);
                    if(!blocked||pauseAttempts>=3||now<nextPause)continue;
                    var session=CurrentSpotify(manager);
                    if(session==null)continue;
                    var info=session.GetPlaybackInfo();
                    if(info.PlaybackStatus!=GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing||
                       !info.Controls.IsPauseEnabled)continue;
                    sawPaused=false;
                    ++pauseAttempts;
                    nextPause=now+750;
                    pendingPause=session.TryPauseAsync().AsTask();
                    owner=session;
                } catch(Exception e) {
                    owner=null;
                    pendingPause=null;
                    Note("Spotify pause control failed: "+e.GetBaseException().Message);
                }
            }
        } finally {
            if(!autoplay.RestorePause(manager) && owner!=null &&
               (pendingPause==null || (pendingPause.Wait(850)&&pendingPause.Result))) {
                // The playback status can lag the accepted pause during game shutdown.
                for(int attempt=0; attempt<10 && !sawPaused &&
                    owner.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    ++attempt) Thread.Sleep(50);
                ResumeOwnedPause(manager,owner);
            }
        }
    }

    static bool SpotifyMetadataSource(string id) {
        if(String.IsNullOrWhiteSpace(id))return false;
        int slash=id.LastIndexOfAny(new[]{'\\','/'});
        string app=id.Substring(slash+1);
        return String.Equals(app,"Spotify",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(app,"Spotify.exe",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(app,"Spotify.Spotify",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(app,"SpotifyAB.SpotifyMusic",StringComparison.OrdinalIgnoreCase) ||
               app.StartsWith("SpotifyAB.SpotifyMusic_",StringComparison.OrdinalIgnoreCase) ||
               app.StartsWith("SpotifyAB.SpotifyMusic!",StringComparison.OrdinalIgnoreCase);
    }

    static int SessionPriority(GlobalSystemMediaTransportControlsSession session,
                               GlobalSystemMediaTransportControlsSession current) {
        int result=Object.Equals(session,current)?1:0;
        try {
            var status=session.GetPlaybackInfo().PlaybackStatus;
            if(status==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)return result+4;
            if(status==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)return result+2;
        } catch(Exception) {}
        return result;
    }

    static DateTimeOffset SessionUpdated(GlobalSystemMediaTransportControlsSession session) {
        try { return session.GetTimelineProperties().LastUpdatedTime; }
        catch(Exception) { return DateTimeOffset.MinValue; }
    }

    static string LogValue(string value) {
        value=value??"";
        return new string(value.Take(160).Select(ch=>Char.IsControl(ch)?' ':ch).ToArray());
    }

    static string SessionLabel(GlobalSystemMediaTransportControlsSession session) {
        if(session==null)return "(none)";
        string id=session.SourceAppUserModelId??"";
        return LogValue(id.Substring(id.LastIndexOfAny(new[]{'\\','/'})+1));
    }

    static void TrackWatcher(string name, ManualResetEvent stop) {
        try {
            using(var map=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.ReadWrite))
            using(var view=map.CreateViewAccessor(0,Size,MemoryMappedFileAccess.ReadWrite))
            using(var changed=new AutoResetEvent(true)) {
                var request=GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                if(!request.Wait(4000)) { Note("Spotify metadata initialization timed out.");return; }
                var manager=request.Result;
                GlobalSystemMediaTransportControlsSession observed=null;
                Note("GSMTC metadata manager ready.");
                int sessionEvents=0, mediaEvents=0, currentEvents=0;
                TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager,SessionsChangedEventArgs> sessionsChanged =
                    (sender,args)=>{Interlocked.Increment(ref sessionEvents);Signal(changed);};
                TypedEventHandler<GlobalSystemMediaTransportControlsSession,MediaPropertiesChangedEventArgs> mediaChanged =
                    (sender,args)=>{Interlocked.Increment(ref mediaEvents);Signal(changed);};
                TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager,CurrentSessionChangedEventArgs> currentChanged =
                    (sender,args)=>{Interlocked.Increment(ref currentEvents);Signal(changed);};
                string lastTitle=null, lastArtist=null;
                bool hadError=false, timedOut=false;
                string previousInventory=null;
                int wake;
                manager.SessionsChanged+=sessionsChanged;
                try {
                    manager.CurrentSessionChanged+=currentChanged;
                    var signals=new WaitHandle[]{stop,changed};
                    while((wake=WaitHandle.WaitAny(signals,2000))!=0) {
                        if(wake!=WaitHandle.WaitTimeout&&stop.WaitOne(50))break;
                        try {
                            int sessions=Interlocked.Exchange(ref sessionEvents,0);
                            int media=Interlocked.Exchange(ref mediaEvents,0);
                            int focus=Interlocked.Exchange(ref currentEvents,0);
                            var current=manager.GetCurrentSession();
                            var available=manager.GetSessions();
                            var candidates=available.Where(item=>SpotifyMetadataSource(item.SourceAppUserModelId)).ToList();
                            if(current!=null&&SpotifyMetadataSource(current.SourceAppUserModelId)&&!candidates.Contains(current))
                                candidates.Add(current);
                            var session=candidates.OrderByDescending(item=>SessionPriority(item,current))
                                .ThenByDescending(SessionUpdated).ThenByDescending(item=>Object.Equals(item,observed))
                                .FirstOrDefault();
                            string inventory=String.Format("total={0} spotify={1} current={2} candidates=[{3}] sources=[{4}]",
                                available.Count,candidates.Count,SessionLabel(current),
                                String.Join(", ",candidates.Select(SessionLabel)),
                                String.Join(", ",available.Take(12).Select(SessionLabel)));
                            if(inventory!=previousInventory||!Object.Equals(session,observed)) {
                                Note("GSMTC sessions "+inventory+" selected="+SessionLabel(session));
                                previousInventory=inventory;
                            }
                            if(!Object.Equals(session,observed)) {
                                if(observed!=null) {
                                    try { observed.MediaPropertiesChanged-=mediaChanged; }
                                    catch(Exception e) { Note("GSMTC unsubscribe failed: "+e.GetType().Name); }
                                }
                                observed=session;
                                if(observed!=null) {
                                    try { observed.MediaPropertiesChanged+=mediaChanged; }
                                    catch(Exception e) { Note("GSMTC subscribe failed; polling continues: "+e.GetType().Name); }
                                }
                            }
                            string title="",artist="";
                            if(observed!=null) {
                                using(var cancel=new CancellationTokenSource()) {
                                    var requestTrack=observed.TryGetMediaPropertiesAsync().AsTask(cancel.Token);
                                    if(!requestTrack.Wait(750)) {
                                        cancel.Cancel();
                                        if(!timedOut)Note("GSMTC metadata read timed out for "+SessionLabel(observed));
                                        timedOut=true;
                                        continue;
                                    }
                                    var track=requestTrack.Result;
                                    if(track==null)continue;
                                    title=track.Title??"";
                                    artist=track.Artist??"";
                                }
                            }
                            timedOut=false;
                            if(title!=lastTitle||artist!=lastArtist) {
                                Publish(view,title,artist);
                                Note(String.Format("GSMTC published seq={0} titleBytes={1} artistBytes={2} wake={3} sessionEvents={4} mediaEvents={5} currentEvents={6} app={7} title=<{8}> artist=<{9}>",
                                    view.ReadInt32(16),view.ReadInt32(20),view.ReadInt32(24),
                                    wake==WaitHandle.WaitTimeout?"poll":"signal",sessions,media,focus,
                                    SessionLabel(observed),LogValue(title),LogValue(artist)));
                                lastTitle=title;lastArtist=artist;
                            } else if(sessions!=0||media!=0) {
                                Note(String.Format("GSMTC metadata unchanged seq={0} sessionEvents={1} mediaEvents={2}",
                                    view.ReadInt32(16),sessions,media));
                            }
                            hadError=false;
                        } catch(Exception e) {
                            if(!hadError)Note("Spotify metadata read failed: "+e.GetBaseException().Message);
                            hadError=true;
                        }
                    }
                } finally {
                    manager.CurrentSessionChanged-=currentChanged;
                    manager.SessionsChanged-=sessionsChanged;
                    if(observed!=null)observed.MediaPropertiesChanged-=mediaChanged;
                }
            }
        } catch(Exception e) { Note("Spotify metadata unavailable: "+e.GetBaseException().Message); }
    }

    static void Signal(EventWaitHandle changed) {
        try { changed.Set(); }
        catch(ObjectDisposedException) { }
    }

    static bool MatchesHostLayout(string helperFolder, string executable) {
        var fileName = Path.GetFileName(executable);

        bool isJaxe = fileName.StartsWith("jaxe", StringComparison.OrdinalIgnoreCase);
        bool isLarp = fileName.StartsWith("larp", StringComparison.OrdinalIgnoreCase);
        var directory = Path.GetDirectoryName(Path.GetFullPath(executable));
        string mods = Path.GetFullPath(helperFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var native = Path.Combine(directory, "native");
        if (String.Equals(fileName, "suspect-native.exe", StringComparison.OrdinalIgnoreCase) &&
            RunnerCatalog.Suspect(native) && RunnerCatalog.HasVise(native) &&
            String.Equals(mods, Path.Combine(native, "plugins"), StringComparison.OrdinalIgnoreCase)) return true;
        var hook = Path.Combine(directory, "VISE-Hook");
        if (RunnerCatalog.HookRunner(fileName) && RunnerCatalog.IsHook(hook) &&
            String.Equals(mods, Path.Combine(hook, "plugins"), StringComparison.OrdinalIgnoreCase)) return true;
        if (String.Equals(fileName, "darner-native.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(directory, "darner_native.dll")) && RunnerCatalog.HasVise(directory) &&
            String.Equals(mods, Path.Combine(directory, "plugins"), StringComparison.OrdinalIgnoreCase)) return true;
        if (!RunnerCatalog.Accepts(executable)) return false;
        if (String.Equals(mods, Path.Combine(directory, "mods"), StringComparison.OrdinalIgnoreCase))
            return true;
        if (String.Equals(mods, Path.Combine(directory, "plugins"), StringComparison.OrdinalIgnoreCase) &&
            RunnerCatalog.HasVise(directory)) return true;
        var parent = Directory.GetParent(directory);
        if (parent != null && String.Equals(Path.GetFileName(directory), "bin", StringComparison.OrdinalIgnoreCase) &&
            String.Equals(mods, Path.Combine(parent.FullName, "mods"), StringComparison.OrdinalIgnoreCase))
            return true;
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if ((isJaxe || isLarp) && !String.IsNullOrEmpty(localAppData)) {
            string appName = isJaxe ? "jaxe" : "larp";
            if (String.Equals(mods, Path.Combine(localAppData, appName, "mods"), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static int SelfTest() {
        using (var stopTest = new ManualResetEvent(false))
        using (var stationTest = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\SpotifyRadioStationWake-" + Process.GetCurrentProcess().Id))
        using (var receiver = EventWaitHandle.OpenExisting(@"Local\SpotifyRadioStationWake-" + Process.GetCurrentProcess().Id)) {
            var handles = new WaitHandle[]{stopTest, receiver};
            stationTest.Set();
            if (WaitHandle.WaitAny(handles, 100) != 1 || receiver.WaitOne(0)) return 31;
            stopTest.Set();
            stationTest.Set();
            if (WaitHandle.WaitAny(handles, 100) != 0) return 32;
        }
        if(!ShouldPause(2,0,true) || ShouldPause(1,0,false) ||
           !ShouldPause(1,DirectTransport,false) || ShouldPause(1,DirectTransport,true))return 16;
        string root = Path.GetFullPath("Test Jaxe");
        string bin = Path.Combine(root, "bin");
        string jaxeExe = Path.Combine(bin, "jaxe.exe");
        string larpExe = Path.Combine(bin, "larp.exe");
        foreach (var name in RunnerCatalog.Examples())
            if (!MatchesHostLayout(Path.Combine(bin, "mods"), Path.Combine(bin, name))) return 23;
        if (MatchesHostLayout(Path.Combine(bin, "mods"), Path.Combine(bin, "vodka-launcher.exe"))) return 24;
        if (!MatchesHostLayout(Path.Combine(root, "mods"), jaxeExe) ||
            !MatchesHostLayout(Path.Combine(bin, "mods") + Path.DirectorySeparatorChar, jaxeExe) ||
            !MatchesHostLayout(Path.Combine(root, "mods"), Path.Combine(root, "jaxe.exe")) ||
            !MatchesHostLayout(Path.Combine(root, "mods"), larpExe) ||
            !MatchesHostLayout(Path.Combine(bin, "mods"), larpExe) ||
            MatchesHostLayout(Path.Combine(root, "other", "mods"), jaxeExe) ||
            MatchesHostLayout(Path.Combine(bin, "mods"), Path.Combine(bin, "other.exe")) ||
            MatchesHostLayout(Path.Combine(bin, "mods"), Path.Combine(root, "other", "bin", "jaxe.exe")))
            return 15;
        var fixture = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try {
            var folder = Path.Combine(fixture,"plugins");
            var runtime = Path.Combine(fixture,"victory-amd.exe");
            if (MatchesHostLayout(folder, runtime)) return 25;
            File.WriteAllText(Path.Combine(fixture,"vise_core.dll"), "");
            File.WriteAllText(Path.Combine(fixture,"ViceHook.dll"), "");
            foreach (var name in RunnerCatalog.Examples())
                if (!MatchesHostLayout(folder, Path.Combine(fixture,name))) return 26;
            if (MatchesHostLayout(folder,Path.Combine(fixture,"vodka-launcher.exe"))) return 27;
        } finally {
            File.Delete(Path.Combine(fixture,"vise_core.dll"));
            File.Delete(Path.Combine(fixture,"ViceHook.dll"));
            Directory.Delete(fixture);
        }
        if(!SpotifyMetadataSource("SpotifyAB.SpotifyMusic_random!Spotify") ||
           !SpotifyMetadataSource(@"C:\Apps\Spotify.exe") ||
           !SpotifyMetadataSource("Spotify.Spotify") ||
           SpotifyMetadataSource("Browser.Spotify") || SpotifyMetadataSource(null))return 14;
        using(var map=MemoryMappedFile.CreateNew(null,Size))
        using(var view=map.CreateViewAccessor()) {
            view.Write(8,1000UL);
            view.Write(4,3);
            if(StationState(view,1050)!=3 || StationState(view,4100)!=0 || StationState(view,950)!=0)return 10;
            view.Write(4,0);
            if(StationState(view,1050)!=0)return 11;
            Publish(view,"Canción ♪","Artista");
            int length=view.ReadInt32(20);
            var title=new byte[length+1];
            view.ReadArray(TrackOffset,title,0,title.Length);
            if(view.ReadInt32(16)!=2||view.ReadInt32(24)!=7||title[length]!=0||
                Encoding.UTF8.GetString(title,0,length)!="Canción ♪")return 12;
            Publish(view,new string('é',300),"");
            length=view.ReadInt32(20);
            title=new byte[length+1];
            view.ReadArray(TrackOffset,title,0,title.Length);
            if(length>=TextBytes||length%2!=0||title[length]!=0||view.ReadInt32(16)!=4)return 13;
        }
        return 0;
    }

    [MTAThread]
    static int Main(string[] args) {
        if(args.Length==1&&args[0]=="--self-test")return SelfTest();
        int pid;
        if(args.Length!=1||!Int32.TryParse(args[0],out pid)||pid<=0)return 2;
        string folder=AppDomain.CurrentDomain.BaseDirectory;
        string name=@"Local\LarpSpotifyRadio-"+pid;
        try {
            using(var game=Process.GetProcessById(pid)) {
                using(var output=new StreamWriter(Path.Combine(folder,"SpotifyRadioDesktop.log"),false)) {
                    log=output;
                    output.AutoFlush=true;
                    try {
                        if(!MatchesHostLayout(folder,game.MainModule.FileName)) {
                            Note("Bridge rejected: runner or radio helper directory does not match the active installation.");
                            return 3;
                        }
                        using(var map=MemoryMappedFile.OpenExisting(name,MemoryMappedFileRights.Read))
                        using(var view=map.CreateViewAccessor(0,Size,MemoryMappedFileAccess.Read)) {
                            if(view.ReadInt32(0)!=Magic) {
                                Note("Bridge rejected: unexpected shared memory signature.");
                                return 4;
                            }
                            Note("Connected to native radio station.");
                            var stop=new ManualResetEvent(false);
                            var metadata=new Thread(()=>TrackWatcher(name,stop));
                            metadata.IsBackground=true;
                            metadata.Start();
                            var pause=new Thread(()=> {
                                try {
                                    using(var spatialMap=MemoryMappedFile.OpenExisting(@"Local\LarpSpotifySpatial-"+pid,MemoryMappedFileRights.ReadWrite))
                                    using(var spatialView=spatialMap.CreateViewAccessor(0,32,MemoryMappedFileAccess.ReadWrite))
                                        WatchGamePause(view,spatialView,stop,pid);
                                } catch(FileNotFoundException) {
                                    WatchGamePause(view,null,stop,pid);
                                }
                            });
                            pause.IsBackground=true;
                            pause.Start();
                            try {
                                using(var sourceStop=OpenSourceStop(pid))
                                    while(!game.WaitForExit(100) && (sourceStop==null || !sourceStop.WaitOne(0))) {}
                                Note(game.HasExited ? "Game host exited. Stopping the metadata watcher and restoring playback."
                                                    : "Radio source stopped. Restoring Spotify playback state.");
                            } finally {
                                stop.Set();
                                bool pauseStopped=pause.Join(2800);
                                if(metadata.Join(1000)&&pauseStopped)stop.Dispose();
                            }
                        }
                    } catch(Exception e) {
                        Note("Spotify helper stopped: "+e.GetBaseException().GetType().Name);
                        return 1;
                    } finally { lock(logLock){log=null;} }
                }
            }
            return 0;
        } catch(Exception e) {
            Note("Spotify helper stopped: "+e.GetBaseException().Message);
            return 1;
        }
    }

    static EventWaitHandle OpenSourceStop(int pid) {
        try { return EventWaitHandle.OpenExisting(@"Local\JaxeRadioSourceStop-"+pid); }
        catch(WaitHandleCannotBeOpenedException) { return null; }
    }
}
