"use strict";

const scene = document.querySelector("#scene");
const gallery = document.querySelector(".gallery");
const frame = document.querySelector(".screen-shell");
const rotationButton = document.querySelector("#rotate-scenes");
const motion = window.matchMedia("(prefers-reduced-motion: reduce)");
let rotating = !motion.matches;
let galleryVisible = false;
let rotationTimer;

function scheduleScene() {
  clearTimeout(rotationTimer);
  rotationButton.textContent = rotating ? "暂停轮播" : "开始轮播";
  if (rotating && galleryVisible && !document.hidden) {
    const next = scene.options[(scene.selectedIndex + 1) % scene.options.length];
    const upcoming = new Image();
    upcoming.src = "./assets/" + next.value + ".webp";
    rotationTimer = setTimeout(() => showScene(scene.selectedIndex + 1), 5500);
  }
}

function showScene(index) {
  scene.selectedIndex = (index + scene.options.length) % scene.options.length;
  const option = scene.selectedOptions[0];
  const url = "./assets/" + option.value + ".webp";
  const colors = option.dataset.colors?.split(" ");
  const cover = document.querySelector("#cover-study");
  const screen = document.querySelector("#screen");
  cover.hidden = !colors;
  screen.hidden = Boolean(colors);
  const picture = colors ? document.querySelector("#cover-art") : screen;
  picture.src = url;
  picture.alt = option.dataset.alt;
  if (frame.dataset.look && frame.dataset.look !== option.value && !motion.matches) {
    document.querySelector(".gallery-stage").animate([{opacity: .72}, {opacity: 1}], {duration: 350});
  }
  frame.dataset.look = option.value;
  if (colors) {
    cover.style.setProperty("--shade", colors[0]);
    cover.style.setProperty("--highlight", colors[3]);
    document.querySelector("#cover-title").textContent = option.text;
    const swatches = colors.map(color => {
      const swatch = document.createElement("span");
      swatch.style.setProperty("--color", color);
      swatch.textContent = color.toUpperCase();
      return swatch;
    });
    document.querySelector("#palette").replaceChildren(...swatches);
  }
  document.querySelector("#screen-original").href = url;
  document.querySelector("#screen-caption").textContent = option.text + " · " + (colors ? "封面取色" : "播放器实机画面");
  document.querySelector("#scene-number").textContent = String(scene.selectedIndex + 1).padStart(2,"0") + " / " + scene.options.length;
  scheduleScene();
}

function chooseScene(index) {
  rotating = false;
  showScene(index);
}

scene.addEventListener("change", () => chooseScene(scene.selectedIndex));
document.querySelector("#previous-scene").addEventListener("click", () => chooseScene(scene.selectedIndex - 1));
document.querySelector("#next-scene").addEventListener("click", () => chooseScene(scene.selectedIndex + 1));
rotationButton.addEventListener("click", () => {
  rotating = !rotating;
  scheduleScene();
});
motion.addEventListener("change", () => {
  rotating = !motion.matches;
  scheduleScene();
});
document.addEventListener("visibilitychange", scheduleScene);
gallery.addEventListener("focusin", event => {
  if (event.target !== rotationButton && event.target.matches(":focus-visible")) {
    rotating = false;
    scheduleScene();
  }
});
new IntersectionObserver(([entry]) => {
  galleryVisible = entry.isIntersecting;
  scheduleScene();
}, {threshold: 0.08}).observe(gallery);
showScene(0);

function markSelected(selector, selected) {
  for (const item of document.querySelectorAll(selector)) {
    item.setAttribute("aria-pressed", String(item === selected));
  }
}

// The listening samples use the desktop player's ten frequencies, gains and default Q.
const presets = {
  flat: {name: "平直", gains: [0,0,0,0,0,0,0,0,0,0], note: "所有频段保持 0 dB，听听原曲的平衡。"},
  rock: {name: "摇滚", gains: [4,3,2,1,-0.5,-1,0,2,4,5], note: "抬起低频与高频，让底鼓的冲击和高音的轮廓更鲜明。"},
  electronic: {name: "电子", gains: [3,2,0,-1,-0.5,1,2,3,4,5], note: "略收中低频，逐段提亮高频，听合成器的颗粒与余响。"}
};
const frequencies = ["32","64","125","250","500","1k","2k","4k","8k","16k"];
const bands = document.querySelector("#bands");
const knobs = frequencies.map(frequency => {
  const band = document.createElement("span");
  band.className = "band";
  const knob = document.createElement("i");
  knob.className = "gain-knob";
  const label = document.createElement("span");
  label.className = "freq";
  label.textContent = frequency;
  band.append(knob, label);
  bands.append(band);
  return knob;
});

const seek = document.querySelector("#seek");
const elapsed = document.querySelector("#elapsed");
const status = document.querySelector("#audio-status");
const playButtons = document.querySelectorAll("[data-play]");
const sounds = new Map();
let selectedPreset = "flat";
let requestedPlayback = false;
let playRequest = 0;
let currentPosition = 0;

function timeLabel(seconds) {
  return Math.floor(seconds / 60) + ":" + String(Math.floor(seconds % 60)).padStart(2,"0");
}

function renderPosition(seconds) {
  currentPosition = seconds;
  seek.value = seconds;
  const stamp = timeLabel(seconds);
  elapsed.textContent = stamp;
  seek.setAttribute("aria-valuetext", stamp + " / " + timeLabel(Number(seek.max)));
  document.querySelector("#wave").style.setProperty("--progress", (seconds / Number(seek.max) * 100) + "%");
}

function renderPlaying(playing) {
  document.body.classList.toggle("playing", playing);
  for (const button of playButtons) {
    button.setAttribute("aria-label", playing ? "暂停潮汐线" : "试听潮汐线");
  }
  document.querySelector("[data-play-label]").textContent = playing ? "暂停《潮汐线》" : "试听《潮汐线》";
}

function soundFor(key) {
  if (sounds.has(key)) return sounds.get(key);
  const audio = new Audio();
  audio.preload = "none";
  audio.src = "./assets/tidal-line" + (key === "flat" ? "" : "-" + key) + ".mp3";
  audio.addEventListener("loadedmetadata", () => {
    if (key !== selectedPreset || !Number.isFinite(audio.duration)) return;
    seek.max = audio.duration;
    document.querySelector("#duration").textContent = timeLabel(audio.duration);
    renderPosition(Math.min(currentPosition, audio.duration));
  });
  audio.addEventListener("timeupdate", () => {
    if (key === selectedPreset && !audio.paused) renderPosition(Math.min(audio.currentTime, Number(seek.max)));
  });
  audio.addEventListener("ended", () => {
    if (key !== selectedPreset) return;
    requestedPlayback = false;
    renderPlaying(false);
    renderPosition(0);
  });
  sounds.set(key, audio);
  return audio;
}

async function playSelected() {
  const request = ++playRequest;
  const audio = soundFor(selectedPreset);
  requestedPlayback = true;
  status.textContent = "";
  try {
    audio.currentTime = currentPosition >= Number(seek.max) ? 0 : currentPosition;
    await audio.play();
    if (request === playRequest) renderPlaying(true);
  } catch {
    if (request !== playRequest) return;
    requestedPlayback = false;
    renderPlaying(false);
    status.textContent = "试听暂时无法播放，请再次点按试听。";
  }
}

for (const button of playButtons) {
  button.addEventListener("click", () => {
    if (!requestedPlayback) {
      playSelected();
      return;
    }
    ++playRequest;
    requestedPlayback = false;
    const audio = soundFor(selectedPreset);
    renderPosition(Math.min(audio.currentTime, Number(seek.max)));
    audio.pause();
    renderPlaying(false);
  });
}

seek.addEventListener("input", () => {
  renderPosition(Number(seek.value));
  const audio = sounds.get(selectedPreset);
  if (audio) audio.currentTime = currentPosition;
});

for (const button of document.querySelectorAll("[data-preset]")) {
  button.addEventListener("click", () => {
    const next = button.dataset.preset;
    if (next === selectedPreset) return;
    const previous = sounds.get(selectedPreset);
    if (previous && !previous.paused) renderPosition(Math.min(previous.currentTime, Number(seek.max)));
    previous?.pause();
    ++playRequest;
    selectedPreset = next;
    const preset = presets[next];
    markSelected("[data-preset]", button);
    knobs.forEach((knob, index) => {
      knob.style.setProperty("--level", (50 - preset.gains[index] * 100 / 12) + "%");
    });
    document.querySelector(".meter").setAttribute("aria-label", preset.name + "预设，各频段增益（dB）：" + preset.gains.join("、"));
    document.querySelector("#preset-note").textContent = preset.note;
    if (requestedPlayback) playSelected();
  });
}

renderPosition(0);
