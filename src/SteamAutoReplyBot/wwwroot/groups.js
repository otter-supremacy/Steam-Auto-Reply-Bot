"use strict";

const groupControls = (() => {
  let profile, groups = [], job = null, selected = new Set(), excluded = new Set();
  let generation = 0, loading = false, loaded = false, statusTimer, confirmAction;
  const keyFor = group => group.kind + ":" + group.id;
  const groupType = group => group.kind === "chat" ? "Group chat" : "Community group";

  function element(tag, content = "", className = "") {
    const node = document.createElement(tag);
    node.textContent = content;
    if (className) node.className = className;
    return node;
  }

  function choice(value, label, active, update, readOnly = false) {
    const row = element("label", "", "check membership-option");
    const input = element("input");
    input.type = "checkbox";
    input.checked = active;
    input.value = value;
    input.addEventListener("change", () => update(input.checked));
    row.append(input, element("span", label));
    if (readOnly) row.append(element("span", "Read-only", "membership-badge"));
    return row;
  }

  function list(kind, title) {
    const group = element("fieldset", "", "membership-list");
    const entries = groups.filter(item => item.kind === kind);
    const rows = element("div", "", "membership-options");
    group.append(element("legend", title + " (" + entries.length + ")"), rows);
    if (!entries.length) rows.append(element("p", "No joined memberships.", "hint"));
    for (const item of entries) {
      const key = keyFor(item);
      rows.append(choice(key, item.name, selected.has(key), active => {
        if (active) selected.add(key); else selected.delete(key);
        updateButtons();
      }, item.readOnly));
    }
    return group;
  }

  function updateButtons() {
    const locked = loading || job?.running || !profile?.session.loggedIn;
    byId("groups-refresh").disabled = Boolean(locked);
    byId("groups-select").disabled = Boolean(locked || !loaded || !groups.length);
    byId("groups-leave").disabled = Boolean(locked || !loaded || !selected.size);
    text("groups-select", groups.length && selected.size === groups.length ? "Clear selection" : "Select all");
    text("groups-leave", selected.size ? "Leave selected (" + selected.size + ")" : "Leave selected");
    for (const input of byId("groups-list").querySelectorAll("input")) {
      input.disabled = Boolean(locked || !loaded);
      input.checked = selected.has(input.value);
    }
    if (loaded && !loading) text("groups-status", groups.length + " joined · " + selected.size + " selected");
  }

  function renderExclusions() {
    const chats = new Map(groups.filter(item => item.kind === "chat").map(item => [item.id, item.name]));
    for (const id of excluded) if (!chats.has(id)) chats.set(id, "Saved group " + id);
    byId("group-exclusion-options").replaceChildren(...Array.from(chats, ([id, name]) =>
      choice(id, name, excluded.has(id), active => {
        if (active) excluded.add(id); else excluded.delete(id);
      })));
    text("exclusion-empty", chats.size ? "" : "Sign in and refresh Joined groups to load chat names.");
  }

  function renderJob() {
    const target = byId("groups-result");
    target.replaceChildren();
    if (!job) return;
    const confirmed = job.results.filter(item => item.status === "left").length;
    if (job.running) {
      target.append(element("p", "Leaving groups… " + job.results.length + " of " + job.total + " checked."));
      return;
    }
    const issues = job.results.filter(item => item.status === "failed" || item.status === "unconfirmed");
    const gone = job.results.filter(item => item.status === "not_joined").length;
    const remaining = job.total - job.results.length;
    target.append(element("p", confirmed + " left · " + gone + " already gone · " + issues.length + " unconfirmed" +
      (remaining ? " · " + remaining + " remaining" : "")));
    if (job.error) target.append(element("p", job.error, "feedback error"));
    if (issues.length) {
      const details = element("details");
      const items = element("ul");
      for (const issue of issues) items.append(element("li", (issue.name || issue.id) + " · " + groupType(issue)));
      details.append(element("summary", "Groups to check in Steam"), items);
      target.append(details);
    }
  }

  async function load() {
    if (!profile?.session.loggedIn || loading) return;
    const current = generation;
    loading = true;
    updateButtons();
    text("groups-status", "Loading Steam memberships…");
    try {
      const data = await api(accountUrl(profile.id, "/groups"));
      if (current !== generation) return;
      groups = data.groups;
      job = data.job;
      const available = new Set(groups.map(keyFor));
      for (const key of selected) if (!available.has(key)) selected.delete(key);
      byId("groups-list").replaceChildren(list("chat", "Group chats"), list("community", "Steam Community groups"));
      renderExclusions();
      renderJob();
      loaded = true;
      if (job?.running) pollJob();
    } catch (error) {
      if (current !== generation) return;
      loaded = false;
      text("groups-status", error.message);
    } finally {
      if (current === generation) {
        loading = false;
        updateButtons();
      }
    }
  }

  function pollJob() {
    clearTimeout(statusTimer);
    const current = generation;
    statusTimer = setTimeout(async () => {
      if (generation !== current || !profile?.session.loggedIn) return;
      try {
        const data = await api(accountUrl(profile.id, "/groups?statusOnly=true"));
        if (generation !== current) return;
        job = data.job;
        renderJob();
        updateButtons();
        if (job?.running) pollJob();
        else { selected.clear(); await load(); }
      } catch {
        if (generation !== current) return;
        text("groups-result", "Group leave status is unavailable. Checking again…");
        pollJob();
      }
    }, 1800);
  }

  function setProfile(next) {
    const changed = next?.id !== profile?.id;
    const connectionChanged = next?.session.loggedIn !== profile?.session.loggedIn;
    profile = next;
    show("groups", Boolean(profile));
    show("group-regulars", Boolean(profile));
    if (changed || connectionChanged) {
      generation++;
      clearTimeout(statusTimer);
      groups = [];
      selected = new Set();
      if (changed) excluded = new Set();
      loading = loaded = false;
      job = null;
      byId("groups-list").replaceChildren();
      byId("groups-result").replaceChildren();
      byId("regulars-people").replaceChildren();
      byId("regulars-choices").replaceChildren(element("legend", "Groups to watch (up to five)"));
      text("regulars-instructions", "");
      byId("regulars-form").hidden = true;
      text("groups-status", "Sign in to load Steam memberships.");
      renderExclusions();
      if (profile?.session.loggedIn) {
        void load();
        if (byId("regulars-details").open) void loadRegulars();
      }
    }
    updateButtons();
    const activity = byId("group-join-activity");
    const entries = profile?.session.groupJoinActivity ?? [];
    const version = JSON.stringify(entries);
    if (activity.dataset.version !== version) {
      activity.dataset.version = version;
      activity.replaceChildren(...entries.slice().reverse().map(entry =>
        element("li", new Date(entry.at).toLocaleString() + " · " + entry.source + " · " + entry.result)));
      if (!entries.length) activity.append(element("li", "No join activity yet."));
    }
  }

  function confirm(title, description, button, execute, items = []) {
    text("group-confirm-title", title);
    text("group-confirm-description", description);
    text("group-confirm-submit", button);
    feedback("group-confirm-feedback");
    show("group-confirm-review", items.length > 0);
    byId("group-confirm-review").open = false;
    byId("group-confirm-list").replaceChildren(...items.map(item => element("li", item.name + " · " + groupType(item))));
    byId("group-confirm-submit").classList.toggle("danger", items.length > 0);
    confirmAction = execute;
    byId("group-confirm").showModal();
  }

  function leaveSelected() {
    const current = generation;
    const selectedGroups = groups.filter(item => selected.has(keyFor(item)));
    const chats = selectedGroups.filter(item => item.kind === "chat").length;
    const requestId = crypto.randomUUID();
    confirm("Leave " + selectedGroups.length + " selected memberships?",
      profile.label + " will leave " + chats + " group chats and " + (selectedGroups.length - chats) +
      " Community groups. You may need new invitations to rejoin.", "Leave groups", async () => {
        if (generation !== current) throw new Error("Select the Steam profile again before leaving groups.");
        const started = await api(accountUrl(profile.id, "/groups"), "POST", {
          requestId, groups: selectedGroups.map(({ kind, id }) => ({ kind, id }))
        });
        if (generation !== current) return;
        job = started;
        renderJob();
        updateButtons();
        pollJob();
      }, selectedGroups);
  }

  async function loadRegulars() {
    const current = generation;
    if (!profile?.session.loggedIn) {
      text("regulars-status", "Sign in to see suggestions.");
      return;
    }
    text("regulars-status", "Loading joined chats and suggestions…");
    try {
      const data = await api(accountUrl(profile.id, "/group-regulars"));
      if (generation !== current) return;
      const watched = new Set(data.groupIds);
      text("regulars-instructions", "People can opt in by typing " + data.consentCommand + " in a watched group.");
      byId("regulars-choices").replaceChildren(element("legend", "Groups to watch (up to five)"),
        ...data.groups.map(item => choice(item.id, item.name, watched.has(item.id), () => {})));
      byId("regulars-people").replaceChildren(...data.suggestions.map(person => {
        const name = person.name || "Steam user " + person.steamId;
        const row = element("li");
        const add = element("button", "Add friend");
        const dismiss = element("button", "Dismiss", "secondary");
        add.type = dismiss.type = "button";
        add.addEventListener("click", () => confirm("Send a Steam friend request?",
          "Send one friend request to " + name + ".", "Send request", () => actOnRegular(current, "add", person.steamId)));
        dismiss.addEventListener("click", () => void actOnRegular(current, "dismiss", person.steamId).catch(error =>
          text("regulars-status", error.message)));
        const actions = element("div", "", "actions");
        actions.append(add, dismiss);
        row.append(element("strong", name), element("p", person.activeDays + " active days · Asked to connect", "hint"), actions);
        return row;
      }));
      byId("regulars-form").hidden = false;
      text("regulars-status", data.suggestions.length ? "Suggestions ready to review." : "No eligible suggestions yet.");
    } catch (error) {
      if (current === generation) text("regulars-status", error.message);
    }
  }

  async function actOnRegular(current, action, steamId) {
    if (generation !== current) throw new Error("The selected Steam profile changed.");
    await api(accountUrl(profile.id, "/group-regulars"), "POST", { action, steamId });
    if (generation === current) await loadRegulars();
  }

  function bind() {
    byId("groups-refresh").addEventListener("click", () => void load());
    byId("groups-select").addEventListener("click", () => {
      selected = selected.size === groups.length ? new Set() : new Set(groups.map(keyFor));
      updateButtons();
    });
    byId("groups-leave").addEventListener("click", leaveSelected);
    byId("group-confirm-cancel").addEventListener("click", () => byId("group-confirm").close());
    byId("group-confirm-form").addEventListener("submit", async event => {
      event.preventDefault();
      const submit = byId("group-confirm-submit");
      submit.disabled = true;
      try { await confirmAction(); byId("group-confirm").close(); }
      catch (error) { feedback("group-confirm-feedback", error.message, true); }
      finally { submit.disabled = false; }
    });
    byId("regulars-details").addEventListener("toggle", () => {
      if (byId("regulars-details").open) void loadRegulars();
    });
    bindForm("regulars-form", "regulars-status", async () => {
      const current = generation;
      const groupIds = Array.from(byId("regulars-choices").querySelectorAll("input:checked"), input => input.value);
      if (groupIds.length > 5) throw new Error("Select up to five groups.");
      await api(accountUrl(profile.id, "/group-regulars"), "PUT", { groupIds });
      if (generation !== current) return;
      await loadRegulars();
      return "Watched groups saved.";
    });
  }

  return { bind, setProfile, excluded: () => Array.from(excluded), setExcluded(ids) {
    excluded = new Set(ids ?? []);
    renderExclusions();
  } };
})();
