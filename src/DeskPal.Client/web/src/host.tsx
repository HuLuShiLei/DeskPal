import { createContext } from "preact";
import { useContext, useEffect, useRef, useState } from "preact/hooks";
import type { Bridge, Command, CommandResult, PresenceView } from "./bridge";
import { t } from "./i18n";
import { Icon } from "./ui";

export interface DialogOptions {
  title: string;
  message?: string;
  /** 醒目显示的一段文字，例如邀请码。 */
  highlight?: string;
  /** 分组列表，内容多时在对话框里滚动，例如更新内容。 */
  sections?: { title: string; items: string[] }[];
  /** 和 select 一起用时显示在选项下面；placeholders 按选中的值换提示文字。 */
  /** pin：掩码显示、只接受数字，满这么多位才能确认。password：掩码显示，原样返回不去掉首尾空格，不足 minLength 位不能确认。 */
  input?: {
    initial?: string;
    placeholder?: string;
    placeholders?: Record<string, string>;
    maxLength?: number;
    minLength?: number;
    required?: boolean;
    pin?: number;
    password?: boolean;
  };
  select?: { options: { value: string; name: string }[]; initial?: string; presentation?: "radio" };
  /** reveals：勾选框放在输入框前面，勾选后才显示输入框；没勾选时 text 为空。 */
  checkbox?: { label: string; initial: boolean; disabled?: boolean; reveals?: boolean };
  okText?: string;
  /** null 表示只有一个按钮。 */
  cancelText?: string | null;
  danger?: boolean;
}

export interface DialogAnswer {
  ok: boolean;
  text: string;
  selected: string;
  checked: boolean;
}

interface Toast {
  id: number;
  text: string;
  error: boolean;
}

export interface Host {
  bridge: Bridge;
  ask(options: DialogOptions): Promise<DialogAnswer>;
  toast(text: string, error?: boolean): void;
  /** 发命令；失败时显示宿主返回的错误。 */
  run(command: Command, success?: string): Promise<CommandResult>;
}

export const HostContext = createContext<Host | null>(null);

export const useHost = () => useContext(HostContext)!;

interface PendingDialog {
  /** 每次 ask 一个新编号，作为对话框的 key：连续两步标题相同时也重新创建，不带着上一步输入的内容。 */
  id: number;
  options: DialogOptions;
  resolve: (answer: DialogAnswer) => void;
}

let dialogSeq = 0;

export function useHostServices(bridge: Bridge) {
  const [dialogs, setDialogs] = useState<PendingDialog[]>([]);
  const [toasts, setToasts] = useState<Toast[]>([]);

  const toast = (text: string, error = false) => {
    const id = Date.now() + Math.random();
    setToasts((list) => [...list, { id, text, error }]);
    setTimeout(() => setToasts((list) => list.filter((x) => x.id !== id)), error ? 6000 : 3000);
  };

  const ask = (options: DialogOptions) =>
    new Promise<DialogAnswer>((resolve) => setDialogs((list) => [...list, { id: ++dialogSeq, options, resolve }]));

  const run = async (command: Command, success?: string) => {
    const result = await bridge.request(command);
    if (!result.ok) toast(result.error ?? t("common.failed"), true);
    else if (success) toast(success);
    return result;
  };

  const close = (answer: DialogAnswer) => {
    setDialogs(([first, ...rest]) => {
      first?.resolve(answer);
      return rest;
    });
  };

  const host: Host = { bridge, ask, toast, run };
  const overlay = (
    <>
      {dialogs[0] && <Dialog key={dialogs[0].id} options={dialogs[0].options} onClose={close} />}
      <div class="toasts" role="status">
        {toasts.map((x) => (
          <div key={x.id} class={x.error ? "toast error" : "toast"}>
            <Icon name={x.error ? "warning" : "accept"} />
            {x.text}
          </div>
        ))}
      </div>
    </>
  );
  return { host, overlay, dialogOpen: dialogs.length > 0 };
}

function Dialog({ options, onClose }: { options: DialogOptions; onClose: (a: DialogAnswer) => void }) {
  const [text, setText] = useState(options.input?.initial ?? "");
  const [selected, setSelected] = useState(options.select?.initial ?? options.select?.options[0]?.value ?? "");
  const [checked, setChecked] = useState(options.checkbox?.initial ?? false);
  const reveals = options.checkbox?.reveals === true;
  const showInput = !!options.input && (!reveals || checked);
  const password = options.input?.password === true;
  const answer = (ok: boolean) => onClose({ ok, text: !showInput ? "" : password ? text : text.trim(), selected, checked });
  const pin = options.input?.pin;
  const blocked = pin
    ? text.length !== pin
    : showInput && ((options.input?.required && text.trim().length === 0) || text.length < (options.input?.minLength ?? 0));
  const form = useRef<HTMLFormElement>(null);
  const checkbox = options.checkbox && (
    <label class="check">
      <input
        type="checkbox"
        checked={checked}
        disabled={options.checkbox.disabled}
        onChange={(e) => setChecked(e.currentTarget.checked)}
      />
      {options.checkbox.label}
    </label>
  );

  useEffect(() => {
    const fallback = options.danger ? "button[type=button]" : "button[type=submit]";
    const first =
      form.current?.querySelector<HTMLElement>("input:not([type=checkbox]):not([type=radio])") ??
      form.current?.querySelector<HTMLElement>(`input:not([type=checkbox]), select, ${fallback}`);
    first?.focus();
    if (first instanceof HTMLInputElement) first.select();
  }, []);

  return (
    <div class="backdrop">
      <form
        ref={form}
        class="dialog"
        role="dialog"
        aria-modal="true"
        aria-label={options.title}
        onSubmit={(e) => {
          e.preventDefault();
          if (!blocked) answer(true);
        }}
        onKeyDown={(e) => {
          if (e.key === "Escape" && options.cancelText !== null) answer(false);
        }}
      >
        <div class="dialog-body">
        <h2>{options.title}</h2>
        {options.message && <p class="dialog-message">{options.message}</p>}
        {options.highlight && <p class="highlight selectable">{options.highlight}</p>}
        {options.sections && (
          <div class="dialog-list">
            {options.sections.map((s) => (
              <section key={s.title}>
                <h3>{s.title}</h3>
                <ul>
                  {s.items.map((item) => (
                    <li key={item}>{item}</li>
                  ))}
                </ul>
              </section>
            ))}
          </div>
        )}
        {options.select?.presentation === "radio" ? (
          <div class="choices" role="radiogroup" aria-label={options.title}>
            {options.select.options.map((o) => (
              <label key={o.value}>
                <input type="radio" name="choice" value={o.value} checked={selected === o.value} onChange={() => setSelected(o.value)} />
                {o.name}
              </label>
            ))}
          </div>
        ) : (
          options.select && (
            <select aria-label={options.title} value={selected} onChange={(e) => setSelected(e.currentTarget.value)}>
              {options.select.options.map((o) => (
                <option key={o.value} value={o.value}>
                  {o.name}
                </option>
              ))}
            </select>
          )
        )}
        {reveals && checkbox}
        {showInput && options.input && (
          <input
            aria-label={reveals ? options.checkbox!.label : options.title}
            autoFocus={reveals}
            value={text}
            placeholder={options.input.placeholders?.[selected] ?? options.input.placeholder}
            maxLength={pin ?? options.input.maxLength}
            type={pin || password ? "password" : "text"}
            inputMode={pin ? "numeric" : undefined}
            autoComplete={pin ? "off" : password ? "new-password" : undefined}
            onInput={(e) => {
              const value = pin ? e.currentTarget.value.replace(/\D/g, "").slice(0, pin) : e.currentTarget.value;
              e.currentTarget.value = value;
              setText(value);
            }}
          />
        )}
        {!reveals && checkbox}
        </div>
        <div class="dialog-buttons">
          {options.cancelText !== null && (
            <button type="button" onClick={() => answer(false)}>
              {options.cancelText ?? t("common.cancel")}
            </button>
          )}
          <button type="submit" class={options.danger ? "primary danger" : "primary"} disabled={blocked}>
            {options.okText ?? t("common.ok")}
          </button>
        </div>
      </form>
    </div>
  );
}

/** 带状态色的标签，例如「● 在聊天」。 */
export function StatusBadge({ view }: { view: PresenceView }) {
  return (
    <span class={`status-badge tv-${view.tone}`}>
      <span class="status-dot" aria-hidden="true" />
      {view.headline}
    </span>
  );
}

/** 应用名一行，窗口标题最多两行；完整内容悬停查看。外层自己显示气泡时传 tip={false}。 */
export function PresenceDetail({ view, tip = true }: { view: PresenceView; tip?: boolean }) {
  if (!view.app && !view.detail) return null;
  return (
    <div class="presence-detail" title={tip ? [view.app, view.detail].filter(Boolean).join("\n") : undefined}>
      {view.app && <p class="presence-app">{view.app}</p>}
      {view.detail && <p class="presence-title">{view.detail}</p>}
    </div>
  );
}

/** 从宿主给的剩余毫秒开始倒数，按整秒跳变边界调度；页面不可见时暂停，恢复可见时立即重算。 */
export function useCountdown(remainingMs: number, resetKey?: unknown) {
  const [state, setState] = useState(() => {
    const now = Date.now();
    return { deadline: now + remainingMs, now };
  });

  useEffect(() => {
    const start = Date.now();
    const deadline = start + remainingMs;
    setState({ deadline, now: start });

    let timer: ReturnType<typeof setTimeout> | null = null;
    const clear = () => {
      if (timer !== null) {
        clearTimeout(timer);
        timer = null;
      }
    };
    const schedule = (now: number) => {
      clear();
      if (document.hidden) return;
      const left = deadline - now;
      if (left <= 0) return;
      // 对齐下一个整秒跳变边界（Math.ceil(left / 1000) 减 1 的时刻），加 10ms 避免定时器早醒空转。
      const delay = (left % 1000 || 1000) + 10;
      timer = setTimeout(() => {
        const current = Date.now();
        setState({ deadline, now: current });
        schedule(current);
      }, delay);
    };
    const onVisibility = () => {
      if (document.hidden) {
        clear();
      } else {
        const current = Date.now();
        setState({ deadline, now: current });
        schedule(current);
      }
    };

    schedule(start);
    document.addEventListener("visibilitychange", onVisibility);
    return () => {
      clear();
      document.removeEventListener("visibilitychange", onVisibility);
    };
  }, [remainingMs, resetKey]);

  return Math.max(0, state.deadline - state.now);
}