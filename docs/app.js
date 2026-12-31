// SearchFlow Landing Page — Interactive Liquid Glass Simulator
(() => {
  const catalog = [
    { title: "Google Chrome", sub: "Browser • C:\\Program Files\\Google\\Chrome", badge: "App", glyph: "C", preview: "Launch Chrome or drag onto the Desktop to create a shortcut at your exact cursor position." },
    { title: "Visual Studio Code", sub: "Developer • Code editor", badge: "App", glyph: "VS", preview: "Opens VS Code cleanly behind SearchFlow's Z-order guard so it always appears in the foreground." },
    { title: "Steam Library", sub: "Reads libraryfolders.vdf & appmanifest_*.acf", badge: "Games", glyph: "S", preview: "Detects installed Steam games automatically and launches via steam://rungameid/<id>." },
    { title: "DisplayFlow: Desktop", sub: "Switch monitors, wallpaper, audio & icons", badge: "Profile", glyph: "DF", preview: "One-click switch to your primary desktop layout, audio endpoint, and saved Desktop folder." },
    { title: "DisplayFlow: Gaming / Rig", sub: "Ultrawide 200 Hz HDR + headset audio", badge: "Profile", glyph: "DF", preview: "Triggers DisplayFlow --apply-profile=\"Gaming\" and recenters SearchFlow on the new primary screen." },
    { title: "HDR & Display Settings", sub: "System • ms-settings:display", badge: "Setting", glyph: "⚙", preview: "60+ Windows 11 Settings pages indexed in English and German — resolution, HDR, sound, Bluetooth, VPN." },
    { title: "Sound & Audio Mixer", sub: "System • ms-settings:apps-volume", badge: "Setting", glyph: "♪", preview: "Jump straight to per-app output/input routing without digging through Windows Settings." },
    { title: "Clipboard History", sub: "SearchFlow • /clip (last 40 entries)", badge: "Clip", glyph: "⎘", preview: "1. https://github.com/coolygoondev/SearchFlow\n2. dotnet build -c Release\n3. Alt + Space Liquid Glass" },
    { title: "Quick Timer: 5m Tea", sub: "SearchFlow • /timer 5m Tea", badge: "Timer", glyph: "◷", preview: "Starts a live countdown badge right inside SearchFlow and raises a native tray notification when done." },
    { title: "Quick Notes", sub: "SearchFlow • /note Buy coffee beans", badge: "Note", glyph: "✎", preview: "Saved locally in %LOCALAPPDATA%\\SearchFlow\\notes.json with live preview inside the results drawer." },
    { title: "project-roadmap.md", sub: "Everything IPC • C:\\Users\\You\\Documents", badge: "MD", glyph: "▤", preview: "# Q1 Roadmap\n- Plugin SDK\n- Custom themes gallery\n- Portable winget package" }
  ];

  const sfShell = document.getElementById("sfShell");
  const sfBar = document.getElementById("sfBar");
  const sfInput = document.getElementById("sfInput");
  const sfResultsWrap = document.getElementById("sfResultsWrap");
  const sfResultsList = document.getElementById("sfResultsList");
  const sfPreview = document.getElementById("sfPreview");
  const sfSettings = document.getElementById("sfSettings");
  const sfGearBtn = document.getElementById("sfGearBtn");
  const sfMicBtn = document.getElementById("sfMicBtn");
  const morphBtn = document.getElementById("morphBtn");
  const pauseMotionBtn = document.getElementById("pauseMotionBtn");

  // Wallpaper switcher
  document.querySelectorAll("[data-wp]").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.body.dataset.wallpaper = btn.dataset.wp;
      document.querySelectorAll("[data-wp]").forEach((b) => b.classList.toggle("active", b === btn));
    });
  });

  // Pause/Resume persistent motion (WCAG 2.2.2)
  pauseMotionBtn?.addEventListener("click", () => {
    const paused = document.body.classList.toggle("motion-paused");
    pauseMotionBtn.textContent = paused ? "Resume Motion" : "Pause Motion";
    pauseMotionBtn.setAttribute("aria-label", paused ? "Resume ambient background animation" : "Pause ambient background animation");
  });

  // Replay Dynamic Island dot-to-bar morph
  morphBtn?.addEventListener("click", () => {
    sfShell.classList.remove("morphing");
    void sfShell.offsetWidth;
    sfShell.classList.add("morphing");
  });

  // Safe local math / unit evaluation for live demo
  function tryEval(raw) {
    const q = raw.trim();
    const unitMatch = q.match(/^(-?\d+(?:[.,]\d+)?)\s*km\s+(?:in|to)\s+mi$/i);
    if (unitMatch) {
      const val = parseFloat(unitMatch[1].replace(",", "."));
      const mi = (val * 0.621371).toFixed(4);
      return {
        title: `${mi} mi`,
        sub: `${val} km → miles`,
        badge: "Unit",
        glyph: "⇄",
        preview: `Instant inline unit conversion:\n${val} km = ${mi} mi\nPress Enter to copy.`
      };
    }

    if (/^[0-9+\-*/().\s]+$/.test(q) && /[+\-*/]/.test(q)) {
      try {
        const val = Function(`"use strict"; return (${q});`)();
        if (Number.isFinite(val)) {
          return {
            title: `= ${Number(val.toFixed(6)).toLocaleString()}`,
            sub: q,
            badge: "Calc",
            glyph: "=",
            preview: `Expression: ${q}\nResult: ${val}\nBuilt-in evaluator also supports sqrt(), pow(), sin(), cos().`
          };
        }
      } catch {
        // Ignore incomplete expression
      }
    }
    return null;
  }

  function renderPreview(item) {
    sfPreview.innerHTML = "";
    const top = document.createElement("div");
    const h = document.createElement("h4");
    h.textContent = item.title;
    const p = document.createElement("p");
    p.style.whiteSpace = "pre-line";
    p.textContent = item.preview;
    top.append(h, p);

    const meta = document.createElement("div");
    meta.className = "sf-preview-meta";
    meta.textContent = `${item.badge} • ${item.sub}`;
    sfPreview.append(top, meta);
  }

  function updateResults(query) {
    const q = query.trim().toLowerCase();
    if (!q) {
      sfResultsWrap.hidden = true;
      return;
    }

    sfSettings.hidden = true;
    sfGearBtn.classList.remove("active");
    sfGearBtn.setAttribute("aria-expanded", "false");

    const matches = [];
    const calc = tryEval(query);
    if (calc) matches.push(calc);

    if (q.startsWith("/timer")) {
      matches.push({
        title: `Start Timer: ${query.slice(6).trim() || "5m"}`,
        sub: "Press Enter to start live countdown + tray alert",
        badge: "Timer",
        glyph: "◷",
        preview: `Command: ${query}\nSupports 30s, 5m, 1h15m, and /timer stop.`
      });
    } else if (q.startsWith("/google")) {
      const term = query.slice(7).trim() || "SearchFlow";
      matches.push({
        title: `Google: ${term}`,
        sub: `https://www.google.com/search?q=${encodeURIComponent(term)}`,
        badge: "Web",
        glyph: "G",
        preview: `Opens default browser to search Google for "${term}".`
      });
    } else if (q.startsWith("/yt")) {
      const term = query.slice(3).trim() || "Liquid Glass";
      matches.push({
        title: `YouTube: ${term}`,
        sub: `https://www.youtube.com/results?search_query=${encodeURIComponent(term)}`,
        badge: "Web",
        glyph: "▶",
        preview: `Opens YouTube search results for "${term}".`
      });
    }

    for (const item of catalog) {
      const hay = `${item.title} ${item.sub} ${item.badge}`.toLowerCase();
      if (hay.includes(q) && !matches.includes(item)) matches.push(item);
    }

    if (matches.length === 0) {
      matches.push({
        title: `Search Everything for "${query}"`,
        sub: "WM_COPYDATA IPC • 100% NTFS instant search",
        badge: "Files",
        glyph: "▤",
        preview: `No built-in demo hit for "${query}". On Windows, SearchFlow queries Everything IPC in under 5 ms across all drives.`
      });
    }

    const shown = matches.slice(0, 5);
    sfResultsList.innerHTML = "";
    shown.forEach((item, idx) => {
      const row = document.createElement("button");
      row.type = "button";
      row.className = "sf-item" + (idx === 0 ? " selected" : "");
      row.setAttribute("role", "option");
      row.setAttribute("aria-selected", idx === 0 ? "true" : "false");

      const left = document.createElement("span");
      left.className = "sf-item-left";

      const ic = document.createElement("span");
      ic.className = "sf-item-icon";
      ic.textContent = item.glyph;

      const txt = document.createElement("span");
      txt.style.minWidth = "0";
      txt.style.display = "flex";
      txt.style.flexDirection = "column";

      const t = document.createElement("span");
      t.className = "sf-item-title";
      t.textContent = item.title;

      const s = document.createElement("span");
      s.className = "sf-item-sub";
      s.textContent = item.sub;

      txt.append(t, s);
      left.append(ic, txt);

      const b = document.createElement("span");
      b.className = "sf-item-badge";
      b.textContent = item.badge;

      row.append(left, b);
      row.addEventListener("mouseenter", () => {
        sfResultsList.querySelectorAll(".sf-item").forEach((el) => {
          el.classList.remove("selected");
          el.setAttribute("aria-selected", "false");
        });
        row.classList.add("selected");
        row.setAttribute("aria-selected", "true");
        renderPreview(item);
      });
      row.addEventListener("click", () => renderPreview(item));
      sfResultsList.append(row);
    });

    renderPreview(shown[0]);
    sfResultsWrap.hidden = false;
  }

  sfInput?.addEventListener("input", (e) => updateResults(e.target.value));
  sfInput?.addEventListener("focus", () => {
    if (!sfSettings.hidden) {
      sfSettings.hidden = true;
      sfGearBtn.classList.remove("active");
      sfGearBtn.setAttribute("aria-expanded", "false");
    }
  });

  // Quick try pills
  document.querySelectorAll(".sf-quick").forEach((btn) => {
    btn.addEventListener("click", () => {
      sfInput.value = btn.dataset.query;
      updateResults(sfInput.value);
      sfInput.focus();
    });
  });

  // Voice Aurora demo
  let voiceTimer = null;
  const voiceSamples = ["chrome", "displayflow", "/timer 5m Tea", "hdr"];
  let voiceIdx = 0;

  sfMicBtn?.addEventListener("click", () => {
    const active = sfBar.classList.toggle("listening");
    sfMicBtn.classList.toggle("active", active);
    sfMicBtn.setAttribute("aria-pressed", active ? "true" : "false");
    clearTimeout(voiceTimer);

    if (active) {
      const sample = voiceSamples[voiceIdx++ % voiceSamples.length];
      sfInput.value = "";
      sfInput.placeholder = "Listening… (Dual Speech 8.0 / Whisper)";
      let i = 0;
      const step = () => {
        if (!sfBar.classList.contains("listening")) return;
        i++;
        sfInput.value = sample.slice(0, i);
        updateResults(sfInput.value);
        if (i < sample.length) {
          voiceTimer = setTimeout(step, 70);
        } else {
          voiceTimer = setTimeout(() => {
            sfBar.classList.remove("listening");
            sfMicBtn.classList.remove("active");
            sfMicBtn.setAttribute("aria-pressed", "false");
            sfInput.placeholder = "Try typing: chrome, 2560*1.5, /timer 5m, /clip, hdr...";
          }, 1500);
        }
      };
      voiceTimer = setTimeout(step, 280);
    } else {
      sfInput.placeholder = "Try typing: chrome, 2560*1.5, /timer 5m, /clip, hdr...";
    }
  });

  // Settings popover toggle & live sliders
  sfGearBtn?.addEventListener("click", () => {
    const open = sfSettings.hidden;
    sfSettings.hidden = !open;
    sfGearBtn.classList.toggle("active", open);
    sfGearBtn.setAttribute("aria-expanded", open ? "true" : "false");
    if (open) sfResultsWrap.hidden = true;
  });

  const blurSlider = document.getElementById("blurSlider");
  const blurVal = document.getElementById("blurVal");
  const opacSlider = document.getElementById("opacSlider");
  const opacVal = document.getElementById("opacVal");

  blurSlider?.addEventListener("input", () => {
    document.documentElement.style.setProperty("--glass-blur", `${blurSlider.value}px`);
    blurVal.textContent = `${blurSlider.value} px`;
  });
  opacSlider?.addEventListener("input", () => {
    document.documentElement.style.setProperty("--glass-opacity", (opacSlider.value / 100).toFixed(2));
    opacVal.textContent = `${opacSlider.value}%`;
  });

  document.querySelectorAll("[data-theme-pill]").forEach((btn) => {
    btn.addEventListener("click", () => {
      sfBar.dataset.theme = btn.dataset.themePill;
      document.querySelectorAll("[data-theme-pill]").forEach((b) => b.classList.toggle("active", b === btn));
    });
  });

  // Settings mini-tabs
  function wireTabGroup(tabSelector, attrPanel) {
    const tabs = Array.from(document.querySelectorAll(tabSelector));
    const panels = tabs.map((t) => document.getElementById(t.getAttribute(attrPanel))).filter(Boolean);

    function activate(tab, moveFocus = false) {
      tabs.forEach((t, i) => {
        const selected = t === tab;
        t.setAttribute("aria-selected", selected ? "true" : "false");
        t.tabIndex = selected ? 0 : -1;
        if (panels[i]) {
          panels[i].hidden = selected ? false : "until-found";
          if (selected) panels[i].tabIndex = 0;
          else panels[i].removeAttribute("tabindex");
        }
      });
      if (moveFocus) tab.focus();
    }

    tabs.forEach((tab, idx) => {
      tab.addEventListener("click", () => activate(tab));
      tab.addEventListener("keydown", (e) => {
        if (e.key === "ArrowRight") activate(tabs[(idx + 1) % tabs.length], true);
        else if (e.key === "ArrowLeft") activate(tabs[(idx - 1 + tabs.length) % tabs.length], true);
      });
    });

    panels.forEach((panel, idx) => {
      panel.addEventListener("beforematch", () => activate(tabs[idx]));
    });
  }

  wireTabGroup(".sf-tab", "data-set-panel");
  wireTabGroup(".tab-btn", "data-panel");

  // DisplayFlow companion switcher
  const dfVisual = document.getElementById("dfVisual");
  const dfMeta = document.getElementById("dfMeta");
  const dfCopy = {
    desktop: ["Studio Headphones + Desk Mic", "Default Icons (Saved layout)"],
    gaming: ["Gaming Headset + USB Mic (auto-retry)", "Dedicated Gaming / Rig Desktop Folder"],
    triple: ["Desktop Speakers + Desk Mic", "All 3 Displays Active (Saved layout)"]
  };

  document.querySelectorAll("[data-df]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const p = btn.dataset.df;
      dfVisual.dataset.profile = p;
      document.querySelectorAll("[data-df]").forEach((b) => b.classList.toggle("active", b === btn));
      const [audio, desk] = dfCopy[p];
      dfMeta.innerHTML = "";
      const s1 = document.createElement("span");
      s1.innerHTML = "<strong>Audio:</strong> ";
      s1.append(document.createTextNode(audio));
      const s2 = document.createElement("span");
      s2.innerHTML = "<strong>Desktop:</strong> ";
      s2.append(document.createTextNode(desk));
      dfMeta.append(s1, s2);
    });
  });

  // Copy buttons
  document.querySelectorAll(".copy-btn").forEach((btn) => {
    btn.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(btn.dataset.copy);
        const orig = btn.textContent;
        btn.textContent = "Copied!";
        setTimeout(() => (btn.textContent = orig), 1400);
      } catch {
        btn.textContent = "Select & Copy";
      }
    });
  });

  // Fallback for browsers without scroll-driven animations
  if (
    !CSS.supports("(animation-timeline: view()) and (animation-range: entry)") &&
    matchMedia("(prefers-reduced-motion: no-preference)").matches
  ) {
    const els = document.querySelectorAll(".section .reveal");
    els.forEach((el) => {
      el.style.transition = "opacity 0.5s ease, transform 0.5s ease";
      el.style.opacity = "0";
      el.style.transform = "translateY(18px)";
    });
    const io = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            entry.target.style.opacity = "1";
            entry.target.style.transform = "translateY(0)";
            io.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.12 }
    );
    els.forEach((el) => io.observe(el));
  }
})();
