import { useState } from "react";
import { LoadingStatus } from "./LoadingStatus.jsx";
import { TransformComponent, TransformWrapper } from "react-zoom-pan-pinch";

export default function AttachmentImagePreview({ src, name, t, onError }) {
  const [loaded, setLoaded] = useState(false);
  return <TransformWrapper centerOnInit minScale={1} maxScale={6} limitToBounds>
    {({ zoomIn, zoomOut, resetTransform }) => <>
      <TransformComponent wrapperClass="attachment-image-viewport" wrapperStyle={{ visibility: loaded ? "visible" : "hidden" }}>
        <img src={src} alt={name} draggable={false} onLoad={() => setLoaded(true)} onError={onError} />
      </TransformComponent>
      {!loaded && <LoadingStatus title={t("attachment_loading")} className="attachment-loading-overlay" />}
      {loaded && <div className="attachment-zoom">
        <button type="button" className="text-button" onClick={() => zoomOut()} aria-label={t("preview_zoom_out")}>−</button>
        <button type="button" className="text-button" onClick={() => resetTransform()} aria-label={t("preview_zoom_reset")}>100%</button>
        <button type="button" className="text-button" onClick={() => zoomIn()} aria-label={t("preview_zoom_in")}>+</button>
      </div>}
    </>}
  </TransformWrapper>;
}
