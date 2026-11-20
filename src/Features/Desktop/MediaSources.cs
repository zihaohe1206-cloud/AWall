using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AWall {
public sealed class AudioSource : DataSource {
  readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
  LoopbackSpectrum capture;
  DateTime retry;
  object latest = new { bands = new double[24] };
  public AudioSource() {
    timer.Tick += delegate {
      Sample();
    };
  }
  public override string Name {
    get { return "audio"; }
  }
  public override object Read(string display) {
    return latest;
  }
  void Sample() {
    if (DateTime.UtcNow < retry)
      return;
    try {
      if (capture == null) {
        capture = new LoopbackSpectrum();
        capture.Open();
      }
      latest = new { bands = capture.Read() };
    } catch (Exception e) {
      Close();
      retry = DateTime.UtcNow.AddSeconds(5);
      latest = new { bands = new double[24], error = e.Message };
    }
    Raise(null, latest);
  }
  public override async Task<object> ReadOnce(string display) {
    if (timer.IsEnabled)
      return latest;
    try {
      using (var one = new LoopbackSpectrum()) {
        one.Open();
        await Task.Delay(100);
        return new { bands = one.Read() };
      }
    } catch (Exception e) {
      return new { bands = new double[24], error = e.Message };
    }
  }
  void Close() {
    if (capture != null) {
      capture.Dispose();
      capture = null;
    }
  }
  public override void Start() {
    retry = DateTime.MinValue;
    Sample();
    timer.Start();
  }
  public override void Stop() {
    timer.Stop();
    Close();
    latest = new { bands = new double[24] };
  }
}

public sealed class MediaSource : DataSource {
  readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
  GlobalSystemMediaTransportControlsSessionManager manager;
  GlobalSystemMediaTransportControlsSession previous;
  string previousTrack, cover;
  object latest = new { available = false };
  int generation;
  bool busy;
  // The in-box split WinMD files do not bind the SDK's WindowsRuntimeSystemExtensions awaiter.
  static async Task<T> Result<T>(IAsyncOperation<T> operation) {
    var completion = new TaskCompletionSource<T>();
    operation.Completed = delegate(IAsyncOperation<T> finished, AsyncStatus status) {
      try {
        if (status == AsyncStatus.Canceled) completion.TrySetCanceled();
        else completion.TrySetResult(finished.GetResults());
      } catch (Exception e) {
        completion.TrySetException(e);
      }
    };
    try {
      return await completion.Task;
    } finally {
      operation.Close();
    }
  }
  public MediaSource() {
    timer.Tick += delegate {
      Poll();
    };
  }
  public override string Name {
    get { return "media"; }
  }
  public override object Read(string display) {
    return latest;
  }
  public override void Start() {
    timer.Start();
    Poll();
  }
  public override void Stop() {
    timer.Stop();
    generation++;
    manager = null;
    previous = null;
    cover = null;
    previousTrack = null;
    latest = new { available = false };
  }
  async void Poll() {
    await ReadSession();
  }
  public override async Task<object> ReadOnce(string display) {
    if (timer.IsEnabled)
      return latest;
    var one = new MediaSource();
    await one.ReadSession();
    return one.latest;
  }
  async Task ReadSession() {
    if (busy)
      return;
    busy = true;
    int ticket = generation;
    try {
      var currentManager =
          manager ?? await Result(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
      if (ticket != generation)
        return;
      manager = currentManager;
      var session = manager.GetCurrentSession();
      object value = new { available = false };
      if (session != null) {
        var props = await Result(session.TryGetMediaPropertiesAsync());
        if (ticket != generation)
          return;
        string track = props.Title + "\n" + props.Artist + "\n" + props.AlbumTitle;
        if (previous != session || track != previousTrack) {
          string art = await Artwork(props.Thumbnail);
          if (ticket != generation)
            return;
          previous = session;
          previousTrack = track;
          cover = art;
        }
        var timeline = session.GetTimelineProperties();
        bool playing = session.GetPlaybackInfo().PlaybackStatus ==
                       GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double position =
            timeline.Position.TotalSeconds +
            (playing ? Math.Max(0, (DateTimeOffset.Now - timeline.LastUpdatedTime).TotalSeconds) : 0);
        value = new { available = true,
                      title = props.Title,
                      artist = props.Artist,
                      album = props.AlbumTitle,
                      cover = cover,
                      playing = playing,
                      position = Math.Round(Math.Min(timeline.EndTime.TotalSeconds, position)),
                      duration = timeline.EndTime.TotalSeconds };
      } else {
        previous = null;
        cover = null;
      }
      latest = value;
      Raise(null, value);
    } catch (Exception e) {
      if (ticket == generation) {
        latest = new { available = false, error = e.Message };
        Raise(null, latest);
      }
    } finally {
      busy = false;
    }
  }
  static async Task<string> Artwork(IRandomAccessStreamReference thumbnail) {
    if (thumbnail == null)
      return null;
    try {
      using (var stream = await Result(thumbnail.OpenReadAsync())) {
        if (stream.Size == 0 || stream.Size > 512 * 1024)
          return null;
        using (var reader = new DataReader(stream.GetInputStreamAt(0))) {
          uint count = await Result(reader.LoadAsync((uint)stream.Size));
          var bytes = new byte[count];
          reader.ReadBytes(bytes);
          return "data:" + stream.ContentType.Split(',')[0] + ";base64," + Convert.ToBase64String(bytes);
        }
      }
    } catch (IOException) {
      return null;
    } catch (System.Runtime.InteropServices.COMException) {
      return null;
    }
  }
  public async Task<bool> Control(string action) {
    var current = manager ?? await Result(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
    var session = current.GetCurrentSession();
    if (session == null)
      return false;
    switch (action) {
    case "toggle":
      return await Result(session.TryTogglePlayPauseAsync());
    case "next":
      return await Result(session.TrySkipNextAsync());
    case "previous":
      return await Result(session.TrySkipPreviousAsync());
    default:
      return false;
    }
  }
}
}
