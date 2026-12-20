import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useRef, useState } from "react";
import { Icon, IconButton, Select, Slider } from "./ui.jsx";

function timeLabel(seconds) {
  const value = Math.floor(Math.max(0, seconds));
  const hours = Math.floor(value / 3600);
  const minutes = Math.floor(value / 60) % 60;
  const rest = String(value % 60).padStart(2, "0");
  return hours ? hours + ":" + String(minutes).padStart(2, "0") + ":" + rest : minutes + ":" + rest;
}

export default function AttachmentMediaPreview({ src, name, video, t, onError }) {
  const media = useRef(null);
  const frame = useRef(null);
  const [playback, setPlayback] = useState({ position: 0, duration: 0, playing: false });
  const [volume, setVolume] = useState(1);
  const [speed, setSpeed] = useState(1);
  const [fullscreen, setFullscreen] = useState(false);
  const [ready, setReady] = useState(false);
  const [buffering, setBuffering] = useState(false);
  const { position, duration, playing } = playback;
  function update(element) {
    setPlayback({ position: element.currentTime, duration: Number.isFinite(element.duration) ? element.duration : 0,
      playing: !element.paused && !element.ended });
  }
  const changed = (event) => {
    if (event.currentTarget.readyState >= 1) setReady(true);
    update(event.currentTarget);
  };
  const resumed = (event) => {
    setBuffering(false);
    changed(event);
  };
  const seekable = duration > 0;
  const Media = video ? "video" : "audio";
  useEffect(() => {
    if (!video || !document.fullscreenEnabled) return;
    const element = frame.current;
    const change = () => setFullscreen(document.fullscreenElement === element);
    document.addEventListener("fullscreenchange", change);
    return () => document.removeEventListener("fullscreenchange", change);
  }, [video]);

  return <div ref={frame} className={video ? "media-preview-video" : "media-preview-audio"} data-loading={!ready || undefined}>
    <Media ref={media} src={src} preload="metadata" aria-label={name} playsInline={video || undefined}
      onLoadedMetadata={changed} onDurationChange={changed} onTimeUpdate={changed} onPlay={changed}
      onWaiting={event => setBuffering(!event.currentTarget.paused)} onPlaying={resumed}
      onPause={resumed} onEnded={resumed} onError={onError} />
    {!ready && <LoadingStatus title={t("attachment_loading")} />}
    {ready && buffering && <LoadingStatus title={t("attachment_loading")} compact className="media-buffering-status" />}
    {ready && <div className="audio-preview">
      <button type="button" className="filled audio-preview-play" aria-label={t(playing ? "audio_pause" : "audio_play")}
        onClick={() => { const element = media.current; if (element.paused) void element.play().catch(onError); else element.pause(); }}>
        {playing ? <span className="audio-preview-pause" aria-hidden="true" /> : <Icon name="play_arrow" />}
      </button>
      <div className="audio-preview-timeline" dir="ltr">
        <Slider aria-label={t("audio_position")} aria-valuetext={timeLabel(position)}
          max={duration || 1} step="0.01" value={Math.min(position, duration)} disabled={!seekable}
          onChange={(event) => { media.current.currentTime = Number(event.target.value); update(media.current); }} />
        <div className="audio-preview-times" aria-hidden="true">
          <span>{timeLabel(position)}</span><span>{seekable ? timeLabel(duration) : "–:–"}</span>
        </div>
      </div>
      {video && <div className="media-video-options">
        <label>{t("audio_volume")}<Slider max={1} step="0.01" value={volume} onChange={(event) => {
          const value = Number(event.target.value);
          media.current.volume = value;
          setVolume(value);
        }} /></label>
        <Select value={speed} aria-label={t("media_playback_speed")} onChange={(event) => {
          const value = Number(event.target.value);
          media.current.playbackRate = value;
          setSpeed(value);
        }}>
          {[0.5, 0.75, 1, 1.25, 1.5, 2].map((rate) => <option key={rate} value={rate}>{rate}×</option>)}
        </Select>
        {document.fullscreenEnabled && <IconButton label={t(fullscreen ? "collapse" : "expand")} onClick={() => {
            const toggle = fullscreen ? document.exitFullscreen() : frame.current.requestFullscreen();
            void toggle.catch(() => {});
          }}>
          <span className="media-fullscreen-icon" data-fullscreen={fullscreen} aria-hidden="true">
            <span /><span /><span /><span />
          </span>
        </IconButton>}
      </div>}
    </div>}
  </div>;
}
