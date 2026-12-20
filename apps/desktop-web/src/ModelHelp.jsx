import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useMemo, useRef, useState } from "react";
import { send } from "./api.js";
import { Composer, Transcript } from "./Conversation.jsx";
import { DetailsButton } from "./ConversationDetails.jsx";
import { Icon, Modal } from "./ui.jsx";

const helpScope = Object.freeze({});

export function ModelHelp({ session, available, configure, subscribe, close, locale, t }) {
  const [messages, setMessages] = useState([]);
  const [partial, setPartial] = useState("");
  const [draft, setDraft] = useState("");
  const [turn, setTurn] = useState("");
  const [failed, setFailed] = useState(false);
  const active = useRef("");
  const streamed = useRef("");

  useEffect(() => {
    const unsubscribe = subscribe((event) => {
      if (session !== event.session || active.current !== event.turn) return;
      if (event.kind === "model_help_delta") {
        streamed.current += event.text;
        setPartial(streamed.current);
        return;
      }
      const reply = event.text || streamed.current;
      if (reply)
        setMessages((rows) => [...rows, { id: event.turn, text: reply }]);
      active.current = "";
      streamed.current = "";
      setTurn("");
      setPartial("");
      setFailed(event.status === "failed");
    });
    return () => {
      unsubscribe();
      void send("model_help_close", { session }).catch(() => {});
    };
  }, [session, subscribe]);

  function submit() {
    const text = draft.trim();
    if (active.current || !text) return;
    const id = crypto.randomUUID();
    active.current = id;
    setMessages((rows) => [...rows, { id, text, user: true }]);
    setTurn(id);
    setFailed(false);
    setDraft("");
    void send("model_help_send", { session, turn: id, text, locale }).catch(() => {
      if (active.current !== id) return;
      active.current = "";
      setTurn("");
      setDraft(text);
      setMessages((rows) => rows.filter((row) => row.id !== id));
      setFailed(true);
    });
  }

  const stop = () => void send("model_help_stop", { session, turn }).catch(() => setFailed(true));
  const blocks = useMemo(() => [
    ...messages.flatMap(({ id, text, user }) => user ? [{ id: id + ":user", kind: "user", content: text }] : [
      { id, kind: "assistant", content: text },
      { id: id + ":end", kind: "reply_end", reply: text },
    ]),
    ...(partial ? [{ id: turn, kind: "assistant", content: partial }] : []),
  ], [messages, partial, turn]);
  return <Modal title={t("model_help_title")} className="model-help" close={close} t={t}
    actions={available && <DetailsButton scope={{ agent: "model-help", run: session }} t={t} />}>
    {available ? <>
      <Transcript blocks={blocks} contextKey={session} scope={helpScope} {...{ locale, t }}
        introduction={<p className="settings-caption">{t("model_help_intro")}</p>}
        latestAccessory={failed ? <p className="setting-error" role="alert">{t("model_help_failed")}</p>
          : turn && !partial && <LoadingStatus title={t("running")} compact />} />
      <Composer t={t} draft={draft} change={setDraft} attachments={[]} delivery="user" generating={Boolean(turn)}
        disabled={Boolean(turn)} submit={submit} stop={stop} />
    </> : <div className="model-help-empty">
      <p>{t("model_help_no_model")}</p>
      <button type="button" className="tonal" onClick={configure}><Icon name="tune" />{t("models")}</button>
    </div>}
  </Modal>;
}
