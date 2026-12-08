const checkbox = document.getElementById("enabled");
const shortcut = document.getElementById("shortcut");

async function load() {
  checkbox.checked = (await browser.storage.local.get("enabled")).enabled === true;
  checkbox.disabled = false;
  checkbox.addEventListener("change", async () => {
    checkbox.disabled = true;
    try {
      await browser.storage.local.set({ enabled: checkbox.checked });
    } catch {
      checkbox.checked = !checkbox.checked;
      shortcut.textContent = "Could not save your choice.";
    } finally {
      checkbox.disabled = false;
    }
  });
  const command = (await browser.commands.getAll()).find(item => item.name === "answer-selection");
  shortcut.textContent = command?.shortcut ? `Assigned shortcut: ${command.shortcut}` :
    "Shortcut not assigned. Use Zen’s Manage Extension Shortcuts after checking for conflicts.";
}

void load().catch(() => { shortcut.textContent = "Could not load add-on settings."; });
