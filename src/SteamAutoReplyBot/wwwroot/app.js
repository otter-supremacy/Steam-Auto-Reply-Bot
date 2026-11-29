"use strict";

const byId = id => document.getElementById(id);
const show = (id, visible) => { byId(id).hidden = !visible; };
const val = id => byId(id).value;
const checked = id => byId(id).checked;
const accountUrl = (id, path = "") => "/api/accounts/" + encodeURIComponent(id) + path;
const weekdays = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
let key = null;
let profiles = [];
let activeId = "";
let settingsId = "";
let sessionState = "";
let zones = null;
let groqStatus = null;
let initialized = false;
let refreshing = false;
let activityVersion = "";
let currentSettingsRequest = 0;
let lastGroqPoll = 0;

function readPairingLink() {
  const candidate = new URLSearchParams(location.hash.slice(1)).get("key");
  if (!candidate) return false;
  key = candidate;
  history.replaceState(null, "", location.pathname + location.search);
  return true;
}

function text(id, value) {
  const element = byId(id);
  if (element.textContent !== value) element.textContent = value;
}

function feedback(id, message = "", error = false) {
  text(id, message);
  byId(id).classList.toggle("error", error);
}

async function api(path, method = "GET", body) {
  const headers = { "X-Steam-Reply-Request": "1" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(path, {
    method, headers, cache: "no-store",
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  if (!response.ok) {
    const payload = await response.json().catch(() => null);
    const message = payload?.error || ({
      400: "Check the form and try again.",
      401: "Open the dashboard again from the tray app or the open command.",
      403: "The local worker rejected the request.",
      404: "This Steam profile is unavailable.",
      429: "Too many requests. Wait a minute and try again."
    })[response.status] || "The local worker could not complete the request.";
    throw Object.assign(new Error(message), { status: response.status });
  }
  return response.status === 204 || response.status === 202 ? null : response.json();
}

function connection(online, message = "") {
  show("dashboard", online);
  show("connect-panel", !online);
  byId("worker-status").dataset.online = String(online);
  text("worker-status", online ? "Local worker running" : "Local worker unavailable");
  if (message) text("connect-message", message);
}

async function refresh() {
  if (refreshing) return;
  refreshing = true;
  try {
    if (key) {
      const pairingKey = key;
      key = null;
      try { await api("/api/session", "POST", { key: pairingKey }); }
      catch (error) {
        if (error.status === undefined) key = pairingKey;
        throw error;
      }
    }
    const state = await api("/api/state");
    connection(true);
    await applyProfiles(state.accounts);
    if (!initialized || Date.now() - lastGroqPoll > 6000) {
      renderGroq(await api("/api/groq"), !initialized);
      initialized = true;
      lastGroqPoll = Date.now();
    }
    if (activeId && byId("activity-details").open) await loadActivity();
  } catch (error) {
    if (error.status === 401 || error.status === undefined)
      connection(false, error.status === 401 ? error.message : "Start the local worker, then try again.");
    else feedback("profile-feedback", error.message, true);
  } finally {
    refreshing = false;
  }
}

async function applyProfiles(accounts, select) {
  const prior = JSON.stringify(profiles.map(({ id, label }) => [id, label]));
  const next = JSON.stringify(accounts.map(({ id, label }) => [id, label]));
  profiles = accounts;
  if (prior !== next || byId("profiles").length === 0) {
    byId("profiles").replaceChildren(...profiles.map(profile => new Option(profile.label, profile.id)));
    if (!profiles.length) byId("profiles").add(new Option("No Steam profiles", ""));
  }
  byId("profiles").disabled = profiles.length === 0;
  const id = profiles.some(profile => profile.id === select) ? select
    : profiles.some(profile => profile.id === activeId) ? activeId : profiles[0]?.id || "";
  if (id !== activeId || (id && settingsId !== id)) await selectProfile(id);
  else renderSession();
}

async function selectProfile(id) {
  const changed = id !== activeId;
  activeId = id;
  byId("profiles").value = id;
  const request = ++currentSettingsRequest;
  settingsId = "";
  show("reply-settings", false);
  if (changed) {
    sessionState = "";
    activityVersion = "";
    byId("events").replaceChildren();
    show("activity-empty", true);
    byId("password-form").reset();
    byId("guard-form").reset();
    byId("password-panel").open = false;
    byId("preview-output").hidden = true;
    for (const target of ["session-feedback", "settings-feedback", "preview-feedback"]) feedback(target);
  }
  renderSession();
  updatePreviewAvailability();
  if (!id) return;
  try {
    const [settings, timeZones] = await Promise.all([
      api(accountUrl(id, "/settings")), zones || api("/api/timezones")
    ]);
    zones = timeZones;
    if (request !== currentSettingsRequest) return;
    populateSettings(settings);
    settingsId = id;
    show("reply-settings", true);
    if (byId("activity-details").open) await loadActivity();
  } catch (error) {
    if (request === currentSettingsRequest) feedback("session-feedback", error.message, true);
  }
}

function renderSession() {
  const profile = profiles.find(item => item.id === activeId);
  groupControls.setProfile(profile);
  show("empty", !profile);
  show("steam-profile", !!profile);
  show("profile-nav", !!profile);
  show("activity", !!profile);
  if (!profile) return;
  const session = profile.session;
  const authenticating = ["connecting", "authenticating", "waiting_qr", "waiting_guard", "waiting_approval", "reconnecting"].includes(session.state);
  text("active-profile", profile.label);
  const detail = session.loggedIn && session.personaName ? session.personaName + " · " + session.detail : session.detail;
  text("session-detail", detail + (profile.paused ? " Replies paused." : ""));
  text("pause", profile.paused ? "Resume replies" : "Pause replies");
  show("signin", !session.loggedIn);
  show("signin-options", !session.loggedIn && !authenticating);
  show("password-panel", !session.loggedIn && !authenticating);
  show("guard-form", session.state === "waiting_guard");
  show("forget", session.loggedIn || session.hasSavedSession || authenticating);
  if (session.state === "waiting_qr" && session.qrPng) {
    const source = "data:image/png;base64," + session.qrPng;
    if (byId("qr-image").getAttribute("src") !== source) byId("qr-image").src = source;
    show("qr-panel", true);
  } else {
    byId("qr-image").removeAttribute("src");
    show("qr-panel", false);
  }
  if (session.state !== sessionState) {
    sessionState = session.state;
    if (session.state === "waiting_guard") byId("guard").focus();
    if (session.loggedIn) feedback("session-feedback");
  }
}

async function loadActivity() {
  const id = activeId;
  const entries = await api(accountUrl(id, "/activity"));
  if (id !== activeId) return;
  const next = JSON.stringify(entries);
  if (activityVersion === next) return;
  activityVersion = next;
  const rows = entries.map(entry => {
    const row = document.createElement("li");
    const time = document.createElement("time");
    time.dateTime = entry.at;
    time.textContent = new Date(entry.at).toLocaleString();
    const message = document.createElement("span");
    message.textContent = entry.message;
    row.append(time, message);
    return row;
  });
  byId("events").replaceChildren(...rows);
  show("activity-empty", entries.length === 0);
}

function populateSettings(settings) {
  const { afk, groupReplies, aiReplies } = settings;
  byId("private-enabled").checked = afk.enabled;
  byId("private-message").value = afk.message;
  byId("private-cooldown").value = afk.cooldownMinutes;
  byId("excluded").value = afk.excludedFriends.join(", ");
  byId("quiet-enabled").checked = afk.quietHours.enabled;
  byId("quiet-start").value = afk.quietHours.start;
  byId("quiet-end").value = afk.quietHours.end;
  byId("timezone").replaceChildren(...zones.map(zone => new Option(zone.label, zone.id)));
  if (!zones.some(zone => zone.id === afk.quietHours.timeZone))
    byId("timezone").add(new Option(afk.quietHours.timeZone, afk.quietHours.timeZone));
  byId("timezone").value = afk.quietHours.timeZone;
  for (const day of weekdays) byId("day-" + day).checked = afk.quietHours.days.includes(day);
  byId("private-ai").checked = aiReplies.privateMessages;
  byId("group-enabled").checked = groupReplies.enabled;
  groupReplies.messages.forEach((message, index) => { byId("group-" + (index + 1)).value = message; });
  byId("group-cooldown").value = groupReplies.cooldownSeconds;
  byId("group-ai").checked = aiReplies.groups;
  groupControls.setExcluded(groupReplies.excludedGroupIds);
  byId("group-auto-leave").checked = Boolean(groupReplies.autoLeaveReadOnlyGroups);
  const join = settings.autoJoinGroups ?? {};
  byId("group-auto-join").checked = Boolean(join.enabled);
  byId("group-join-direct").checked = join.directInvites ?? true;
  byId("group-join-private").checked = join.privateLinks ?? true;
  byId("group-join-group").checked = join.groupLinks ?? true;
  byId("group-join-ai").checked = Boolean(join.smartDetection);
  byId("group-join-limit").value = join.dailyLimit ?? 5;
  byId("gpt-prompt").value = aiReplies.instructions;
  byId("qwen-prompt").value = aiReplies.qwenInstructions || "";
  byId("ai-limit").value = aiReplies.dailyLimit;
  byId("ai-cooldown").value = aiReplies.cooldownSeconds;
  updateReplyControls();
}

function updateReplyControls() {
  byId("private-ai").disabled = !checked("private-enabled");
  byId("group-ai").disabled = !checked("group-enabled");
  for (const index of [1, 2, 3]) byId("group-" + index).required = checked("group-enabled");
}

function replyForm() {
  return {
    afk: {
      enabled: checked("private-enabled"), message: val("private-message"),
      cooldownMinutes: Number(val("private-cooldown")),
      excludedFriends: val("excluded").trim().split(/[\s,]+/).filter(Boolean),
      quietHours: {
        enabled: checked("quiet-enabled"), timeZone: val("timezone"),
        start: val("quiet-start"), end: val("quiet-end"),
        days: weekdays.filter(day => checked("day-" + day))
      }
    },
    groupReplies: {
      enabled: checked("group-enabled"), messages: [val("group-1"), val("group-2"), val("group-3")],
      cooldownSeconds: Number(val("group-cooldown")),
      excludedGroupIds: groupControls.excluded(),
      autoLeaveReadOnlyGroups: checked("group-auto-leave")
    },
    autoJoinGroups: {
      enabled: checked("group-auto-join"), directInvites: checked("group-join-direct"),
      privateLinks: checked("group-join-private"), groupLinks: checked("group-join-group"),
      smartDetection: checked("group-join-ai"), dailyLimit: Number(val("group-join-limit"))
    },
    aiReplies: {
      privateMessages: checked("private-enabled") && checked("private-ai"),
      groups: checked("group-enabled") && checked("group-ai"),
      instructions: val("gpt-prompt").trim(), qwenInstructions: val("qwen-prompt").trim() || null,
      dailyLimit: Number(val("ai-limit")), cooldownSeconds: Number(val("ai-cooldown"))
    }
  };
}

function renderGroq(status, setMode = false) {
  groqStatus = status;
  text("key-status", status.gptConfigured ? "Main key saved" : "Main key missing");
  byId("remove-key").disabled = !status.gptConfigured || byId("remove-key").dataset.busy === "true";
  if (setMode) {
    byId("qwen-mode").value = status.qwenMode;
    updateQwenField();
  }
  text("gpt-usage", "GPT today · " + status.requestBudgets.gpt + " / " + status.requestBudgets.limit
    + " requests · " + status.tokens.gpt.totalTokens + " tokens");
  text("qwen-usage", "Qwen today · " + status.requestBudgets.qwen + " / " + status.requestBudgets.limit
    + " requests · " + status.tokens.qwen.totalTokens + " tokens");
  const model = status.lastReplyModel ? " · Last model: " + status.lastReplyModel : "";
  const handoff = status.lastReplyHandedOff ? " (GPT handed off to Qwen)" : "";
  text("groq-result", "Resets at midnight UTC. " + status.status + model + handoff);
  updatePreviewAvailability();
}

function updateQwenField() {
  show("qwen-key-field", val("qwen-mode") === "separate");
}

function updatePreviewAvailability() {
  const message = !activeId ? "Add a Steam profile to preview a reply."
    : !groqStatus?.configured ? "Save a Groq key to generate a preview." : "";
  const generate = byId("generate");
  generate.disabled = !!message || generate.dataset.busy === "true";
  const model = byId("preview-model");
  model.querySelector('[value="qwen"]').disabled = !groqStatus?.qwenConfigured;
  if (model.selectedOptions[0]?.disabled) model.value = "auto";
  text("preview-availability", message);
  show("preview-availability", !!message);
}

async function act(button, target, operation) {
  if (button.dataset.busy === "true") return;
  button.dataset.busy = "true";
  button.disabled = true;
  feedback(target, "Working…");
  try {
    const message = await operation();
    feedback(target, message || "");
  } catch (error) {
    feedback(target, error.message, true);
  } finally {
    delete button.dataset.busy;
    button.disabled = false;
    if (button.id === "generate") updatePreviewAvailability();
    if (button.id === "remove-key") button.disabled = !groqStatus?.gptConfigured;
  }
}

function bindForm(id, target, handler) {
  const form = byId(id);
  form.addEventListener("submit", event => {
    event.preventDefault();
    void act(form.querySelector('[type="submit"]'), target, handler);
  });
}

async function fetchProfiles(select) {
  const state = await api("/api/state");
  await applyProfiles(state.accounts, select);
}

for (const day of weekdays) {
  const label = document.createElement("label");
  label.className = "check";
  const checkbox = document.createElement("input");
  checkbox.id = "day-" + day;
  checkbox.type = "checkbox";
  label.append(checkbox, day[0].toUpperCase() + day.slice(1, 3));
  byId("quiet-days").append(label);
}

byId("profiles").addEventListener("change", () => void selectProfile(val("profiles")));
byId("retry").addEventListener("click", () => void refresh());
byId("private-enabled").addEventListener("change", updateReplyControls);
byId("group-enabled").addEventListener("change", updateReplyControls);
byId("qwen-mode").addEventListener("change", updateQwenField);
byId("activity-details").addEventListener("toggle", () => {
  if (activeId && byId("activity-details").open)
    void loadActivity().catch(error => feedback("session-feedback", error.message, true));
});

bindForm("add-profile", "profile-feedback", async () => {
  const profile = await api("/api/accounts", "POST", { label: val("profile-label") });
  byId("profile-label").value = "";
  await fetchProfiles(profile.id);
  return "Profile added.";
});

async function login(method, inputs = {}) {
  const id = activeId;
  await api(accountUrl(id, "/login"), "POST", { method, ...inputs });
  await fetchProfiles();
  return "Sign-in started.";
}
byId("qr").addEventListener("click", () => void act(byId("qr"), "session-feedback", () => login("qr")));
bindForm("password-form", "session-feedback", () => {
  const password = val("password");
  byId("password").value = "";
  return login("password", { loginName: val("login-name"), password });
});
bindForm("guard-form", "session-feedback", async () => {
  const code = val("guard");
  byId("guard").value = "";
  await api(accountUrl(activeId, "/guard"), "POST", { code });
  return "Code submitted.";
});
byId("pause").addEventListener("click", () => void act(byId("pause"), "session-feedback", async () => {
  const profile = profiles.find(item => item.id === activeId);
  await api(accountUrl(profile.id, profile.paused ? "/resume" : "/pause"), "POST");
  await fetchProfiles();
  return profile.paused ? "Replies resumed." : "Replies paused.";
}));
byId("forget").addEventListener("click", () => void act(byId("forget"), "session-feedback", async () => {
  await api(accountUrl(activeId, "/forget"), "POST");
  await fetchProfiles();
  return "Steam session ended.";
}));
byId("remove-profile").addEventListener("click", () => {
  const profile = profiles.find(item => item.id === activeId);
  if (!profile || !window.confirm("Remove the local profile “" + profile.label + "” and its reply settings?")) return;
  void act(byId("remove-profile"), "profile-feedback", async () => {
    await api(accountUrl(profile.id), "DELETE");
    await fetchProfiles();
    return "Profile removed.";
  });
});
bindForm("reply-settings", "settings-feedback", async () => {
  const id = activeId;
  const settings = await api(accountUrl(id, "/settings"), "PUT", replyForm());
  if (activeId !== id) return;
  populateSettings(settings);
  return "Reply settings saved.";
});

bindForm("key-form", "key-feedback", async () => {
  const key = val("groq-key");
  byId("groq-key").value = "";
  renderGroq(await api("/api/groq/key", "PUT", { key }));
  return "Key saved. Generate a preview to check access.";
});
byId("remove-key").addEventListener("click", () => void act(byId("remove-key"), "key-feedback", async () => {
  renderGroq(await api("/api/groq/key", "DELETE"));
  if (groqStatus.qwenMode === "shared") feedback("qwen-feedback", "Save a main key to resume shared Qwen access.");
  return "Main key removed.";
}));
bindForm("qwen-form", "qwen-feedback", async () => {
  const key = val("qwen-key");
  byId("qwen-key").value = "";
  const mode = val("qwen-mode");
  const status = await api("/api/groq/qwen", "PUT", { mode, key });
  renderGroq(status, true);
  if (mode === "off") return "Qwen is off.";
  return status.qwenConfigured ? "Qwen settings saved. Preview with Qwen to check access."
    : "Qwen is set to share the main key. Save a main key to use it.";
});
bindForm("preview-form", "preview-feedback", async () => {
  show("preview-output", false);
  const profile = activeId;
  const { reply, details } = await api("/api/groq/preview", "POST", {
    accountId: profile, message: val("sample"), startWith: val("preview-model")
  });
  renderGroq(details);
  if (profile !== activeId) return;
  if (!reply) throw new Error(details.status === "AI reply generated" ? "No preview was generated. Try again shortly." : details.status);
  text("preview-output", reply);
  show("preview-output", true);
  return "Preview ready.";
});

groupControls.bind();
const viewTabs = [byId("workspace-tab"), byId("owner-tab")];
function showView(selectedTab) {
  for (const tab of viewTabs) {
    const active = tab === selectedTab;
    tab.setAttribute("aria-selected", String(active));
    tab.tabIndex = active ? 0 : -1;
    show(tab.getAttribute("aria-controls"), active);
  }
}
for (const tab of viewTabs) {
  tab.addEventListener("click", () => showView(tab));
  tab.addEventListener("keydown", event => {
    if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    event.preventDefault();
    const next = event.key === "Home" ? viewTabs[0] : event.key === "End" ? viewTabs[1]
      : viewTabs[1 - viewTabs.indexOf(tab)];
    showView(next);
    next.focus();
  });
}
byId("owner-welcome").showModal();
readPairingLink();
window.addEventListener("hashchange", () => { if (readPairingLink()) void refresh(); });
void refresh();
window.setInterval(() => { if (!document.hidden) void refresh(); }, 2500);
document.addEventListener("visibilitychange", () => { if (!document.hidden) void refresh(); });
