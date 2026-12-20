import { LoadingStatus } from "./LoadingStatus.jsx";
import { DialogFooter, Modal } from "./ui.jsx";

export function LoadingDialog({ title, progress, subtitle, actionLabel, onAction, disabled = false, t, locale, className = "" }) {
  return <Modal title={title} close={onAction} closeDisabled={disabled} heading={false}
    className={"loading-dialog " + className} t={t}>
    <LoadingStatus {...{ title, progress, subtitle, locale }} />
    <DialogFooter>
      <button className="filled" type="button" onClick={onAction} disabled={disabled} autoFocus>{actionLabel}</button>
    </DialogFooter>
  </Modal>;
}
