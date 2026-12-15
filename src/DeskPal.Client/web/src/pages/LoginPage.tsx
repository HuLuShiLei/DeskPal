import { useEffect, useRef, useState } from "preact/hooks";
import type { Bridge } from "../bridge";
import { t } from "../i18n";
import { Icon, TitleBar } from "../ui";

export function LoginPage({ bridge }: { bridge: Bridge }) {
  const [register, setRegister] = useState(false);
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [signupCode, setSignupCode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // 服务器：有已保存的地址时收起成一行，单击「更改」后原地换成输入框，不再收起；没有已保存的地址时直接显示输入框。
  const [server, setServer] = useState({ url: "", shown: "" });
  const [serverEditing, setServerEditing] = useState(false);
  const [serverInput, setServerInput] = useState("");
  const userNameInput = useRef<HTMLInputElement>(null);
  const passwordInput = useRef<HTMLInputElement>(null);
  const serverField = useRef<HTMLInputElement>(null);

  useEffect(() => {
    bridge.on((m) => {
      if (m.type === "login") {
        setUserName(m.userName);
        setNotice(m.notice ?? null);
        setServer({ url: m.server, shown: m.serverShown });
        if (m.server) (m.userName ? passwordInput : userNameInput).current?.focus();
        else setServerEditing(true);
      }
    });
    bridge.notify({ type: "ready" });
  }, []);

  // 动态插入的输入框 autoFocus 不生效，展开后在这里聚焦并全选。
  useEffect(() => {
    if (serverEditing) serverField.current?.select();
  }, [serverEditing]);

  const editServer = () => {
    setServerInput(server.url);
    setServerEditing(true);
  };


  const submit = async (e: Event) => {
    e.preventDefault();
    setError(null);
    setBusy(true);
    // 收起时不带 serverUrl，宿主用已保存的地址。
    const serverUrl = serverEditing ? serverInput : undefined;
    const result = await bridge.request(
      register
        ? { type: "auth.register", userName, password, displayName, signupCode, serverUrl }
        : { type: "auth.login", userName, password, serverUrl },
    );
    setBusy(false);
    if (!result.ok) setError(result.error ?? t("login.failed"));
  };

  return (
    <div class="window">
      <div class="chrome">
        <TitleBar bridge={bridge} title={register ? t("login.registerTitle") : t("login.title")} />
      </div>
      <form class="login" onSubmit={submit}>
        <div class="login-brand">
          <span class="app-mark large" aria-hidden="true">
            D
          </span>
          <h1>DeskPal</h1>
          <p class="hint-text">{t("login.tagline")}</p>
        </div>
        <div class="segmented" role="tablist">
          <button type="button" role="tab" aria-selected={!register} onClick={() => setRegister(false)}>
            {t("login.login")}
          </button>
          <button type="button" role="tab" aria-selected={register} onClick={() => setRegister(true)}>
            {t("login.register")}
          </button>
        </div>
        {serverEditing ? (
          <div class="login-field">
            <div class="login-field-head">
              <label for="login-server">{t("login.serverAddress")}</label>
            </div>
            <input
              id="login-server"
              ref={serverField}
              value={serverInput}
              spellcheck={false}
              autocomplete="off"
              onInput={(e) => setServerInput(e.currentTarget.value)}
            />
            <p class="hint-text">{t("login.serverHint")}</p>
          </div>
        ) : (
          <div class="login-server">
            <span>{t("login.server")}</span>
            <span class="login-server-value" title={server.url}>
              {server.shown}
            </span>
            <button type="button" class="subtle" disabled={busy} onClick={editServer}>
              {t("login.serverChange")}
            </button>
          </div>
        )}
        <label>
          {t("login.userName")}
          <input ref={userNameInput} value={userName} autoFocus onInput={(e) => setUserName(e.currentTarget.value)} required />
        </label>
        <label>
          {t("login.password")}
          <input ref={passwordInput} type="password" value={password} onInput={(e) => setPassword(e.currentTarget.value)} required />
        </label>
        {register && (
          <label>
            {t("login.displayName")}
            <input value={displayName} maxLength={20} onInput={(e) => setDisplayName(e.currentTarget.value)} required />
          </label>
        )}
        {register && (
          <label>
            {t("login.signupCode")}
            <input value={signupCode} maxLength={16} placeholder={t("login.signupCodeHint")} onInput={(e) => setSignupCode(e.currentTarget.value)} />
          </label>
        )}
        {notice && !error && (
          <p class="infobar" role="status">
            <Icon name="info" />
            {notice}
          </p>
        )}
        {error && (
          <p class="infobar error" role="alert">
            <Icon name="warning" />
            {error}
          </p>
        )}
        <button type="submit" class="primary wide" disabled={busy}>
          {busy ? t("common.pleaseWait") : register ? t("login.register") : t("login.login")}
        </button>
      </form>
    </div>
  );
}
