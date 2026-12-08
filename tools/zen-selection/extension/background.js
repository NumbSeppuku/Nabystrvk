const host = "app.nabyscape.zen_selection";
let busy = false;
let badgeTimer;

function selectedText(expectedUrl) {
  if (window.location.href !== expectedUrl || document.visibilityState !== "visible" ||
      !document.hasFocus() || document.activeElement?.matches("input, textarea, :read-write")) return null;
  const selection = window.getSelection();
  if (!selection || selection.isCollapsed || selection.rangeCount !== 1) return null;
  const text = selection.toString().trim();
  return text.length > 0 && text.length <= 2500 ? text : null;
}

async function status(badge, title) {
  clearTimeout(badgeTimer);
  await browser.action.setTitle({ title });
  await browser.action.setBadgeText({ text: badge });
  badgeTimer = setTimeout(() => {
    void browser.action.setBadgeText({ text: "" }).catch(() => {});
    void browser.action.setTitle({ title: "NabyScape Zen Selection" }).catch(() => {});
  }, 5000);
}

browser.commands.onCommand.addListener(async (command, tab) => {
  if (command !== "answer-selection" || !tab?.active || tab.incognito || !Number.isInteger(tab.id) ||
      !/^https?:\/\//.test(tab.url ?? "") || busy) return;
  busy = true;
  try {
    if ((await browser.storage.local.get("enabled")).enabled !== true) {
      await status("OFF", "Enable selected-text answers in this add-on and NabyScape first.");
      return;
    }
    const [{ result } = {}] = await browser.scripting.executeScript({
      target: { tabId: tab.id, frameIds: [0] },
      func: selectedText,
      args: [tab.url]
    });
    if (typeof result !== "string" || !result) {
      await status("SEL", "Highlight one question and its lettered choices in the page first.");
      return;
    }
    if ((await browser.storage.local.get("enabled")).enabled !== true) return;
    const reply = await browser.runtime.sendNativeMessage(host, { selection: result });
    if (reply?.accepted !== true)
      await status("!", "Use one question and sequential A, B, C choices. Check that Gemini and the closed island are ready.");
  } catch {
    await status("!", "Selected-text answer unavailable. Check add-on permissions and Windows helper setup.");
  } finally {
    busy = false;
  }
});
