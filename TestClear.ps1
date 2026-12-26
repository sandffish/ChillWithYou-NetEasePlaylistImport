$ErrorActionPreference = 'Stop'
$src = Get-Content "$PSScriptRoot/src/RemoteTracks.cs" -Raw
$bridge = Get-Content "$PSScriptRoot/src/MusicServiceBridge.cs" -Raw
$body = $bridge.Substring($bridge.IndexOf('public static int ClearImportedMusic()'))
$body = $body.Substring(0,$body.IndexOf('public static void RemoveRemoteMusic'))
$test = @"
namespace BepInEx { public class Paths { public static string ConfigPath; } }
namespace Bulbul {
    enum AudioTag {Local}
    enum AudioMode {Normal}
    class GameAudioInfo {
        public bool IsUnlocked, IsManualUnlocked;
        public AudioMode PathType;
        public AudioTag Tag;
        public object AudioClip, OverwriteCreditForMobile, OverwriteTitleForMobile;
        public string Title,Credit,LocalPath,UUID;
        public int disposed;
        public void Dispose(){disposed++;}
    }
}
namespace NetEasePlaylistImport {
class NetEasePlaylistPlugin {
    public static NetEasePlaylistPlugin Log=new();
    public void LogWarning(string message){}
    public void LogInfo(string message){}
    public void LogError(string message){}
}
class Subject<T>{public void OnNext(T item){}}
class RemoteAudioService{public static void ClearAll(){}}
class Fake {
    public List<GameAudioInfo> CurrentPlayList=new(), all=new(), shuffle=new();
    public List<string> PlaylistOrder=new(),FavoriteAudioUUIDs=new(),ExcludedFromPlaylistUUIDs=new();
    public GameAudioInfo PlayingMusic {get;set;}
    public Fake MusicService=>this;
    public void Stop(){PlayingMusic=null;}
    public void SetIsAllExcludedMusicFromPlaylist(){}
}
public static class TestClear {
    static Fake _currentService=new(),_facilityMusic=new();
    static object DirtyForRemoveProperty=null;
    static System.Reflection.FieldInfo RemoveLocalMusicSubjectField=null;
    static Fake GetMusicSetting()=>_currentService;
    static List<GameAudioInfo> GetAllMusicList(Fake f)=>f.all;
    static List<GameAudioInfo> GetShuffleList(Fake f)=>f.shuffle;
    static void SaveMusicSetting(){}
    static void SetPropertyPrivate(object a, Fake b, bool c){}
    static void ShowPausedState(){}
    static void CancelPlaybackOperation(){}
    static void MarkMusicUiDirty(){}
    $body
    public static int Run(string dir){
        Paths.ConfigPath=dir;
        var f=_currentService;
        RemoteTrackStore.Initialize();
        var records=RemoteTrackStore.Snapshot();
        var local=new GameAudioInfo{UUID="local",LocalPath="song.mp3"};
        var original=new GameAudioInfo{UUID="original"};
        f.all.Add(local); f.all.Add(original);
        var imports=records.Select(r=>RemoteTracks.CreateGameAudioInfo(r,null)).ToList();
        f.all.AddRange(imports);
        f.CurrentPlayList.AddRange(f.all.Take(6));
        f.shuffle.AddRange(f.all.AsEnumerable().Reverse());
        f.PlaylistOrder.AddRange(f.all.Select(x=>x.UUID));
        f.FavoriteAudioUUIDs.AddRange(f.PlaylistOrder);
        f.ExcludedFromPlaylistUUIDs.AddRange(f.PlaylistOrder);
        f.PlayingMusic=local;
        string temp=RemoteTrackStore.StatePath+".clear.tmp";
        using(var file=File.Open(temp,FileMode.Create,FileAccess.Write,FileShare.None)){
            try{ClearImportedMusic();throw new Exception("expected IO error");}catch(IOException){}
        }
        if(RemoteTrackStore.Count!=records.Count || f.all.Count!=records.Count+2)throw new Exception("failed write");
        if(ClearImportedMusic()!=records.Count || ClearImportedMusic()!=0 || f.PlayingMusic!=local ||
           f.all.Count!=2 || f.shuffle.Count!=2 || f.CurrentPlayList.Count!=2 || f.FavoriteAudioUUIDs.Count!=2 ||
           f.PlaylistOrder.Count!=2 || f.ExcludedFromPlaylistUUIDs.Count!=2 || imports.Any(x=>x.disposed!=1) ||
           local.disposed!=0 || original.disposed!=0)throw new Exception("clear");
        RemoteTrackStore.Initialize();
        if(RemoteTrackStore.Count!=0)throw new Exception("reload");
        var backup=Path.Combine(Path.GetDirectoryName(RemoteTrackStore.StatePath),"state.before-clear.json");
        if(JsonConvert.DeserializeObject<ModStateFile>(File.ReadAllText(backup)).Tracks.Count!=records.Count)throw new Exception("backup");
        RemoteTrackStore.Upsert(records[0]);
        f.PlayingMusic=RemoteTracks.CreateGameAudioInfo(records[0],null);
        f.all.Add(f.PlayingMusic);
        if(ClearImportedMusic()!=1 || f.PlayingMusic!=null || f.all.Count!=2)throw new Exception("repeat");
        return records.Count;
    }
}
}
"@
Add-Type -CompilerOptions "/nowarn:1701" -TypeDefinition ($src + [Environment]::NewLine + $test) -ReferencedAssemblies @('System.Threading','System.Linq','System.Collections','System.Runtime', [Newtonsoft.Json.JsonConvert].Assembly.Location)
$dir = (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$folder = New-Item -ItemType Directory -Path "$dir/NetEasePlaylistImport" -Force
Copy-Item "$PSScriptRoot/../BepInEx/config/NetEasePlaylistImport/state.json" $folder.FullName
try {
    [NetEasePlaylistImport.TestClear]::Run($dir)
} finally {
    foreach ($name in "state.json","state.before-clear.json","state.json.clear.tmp") {
        $path = Join-Path $folder.FullName $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    [IO.Directory]::Delete($folder.FullName)
    [IO.Directory]::Delete($dir)
}


