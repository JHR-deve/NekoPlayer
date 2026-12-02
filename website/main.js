"use strict";

const themes = {
  resonance: ["色彩共振 · 动态背景实机画面", "色彩共振播放页，银色光带穿过专辑封面和逐字歌词"],
  rain: ["雨窗 · 自定义图片背景实机画面", "自定义雨窗背景，窗上的雨滴映衬浅色歌词"],
  moon: ["月夜 · 自定义图片背景实机画面", "自定义月夜背景，弯月和深色天空映衬暖色歌词"]
};

for (const button of document.querySelectorAll("[data-theme]")) {
  button.addEventListener("click", () => {
    const key = button.dataset.theme;
    document.querySelector(".screen-shell").dataset.look = key;
    const screen = document.querySelector("#screen");
    screen.src = "./assets/" + key + ".webp";
    screen.alt = themes[key][1];
    document.querySelector("#screen-original").href = screen.src;
    document.querySelector("#screen-caption").textContent = themes[key][0];
    markSelected("[data-theme]", button);
  });
}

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

function renderPosition(seconds) {
  currentPosition = seconds;
  seek.value = seconds;
  const stamp = "0:" + String(Math.floor(seconds)).padStart(2, "0");
  elapsed.textContent = stamp;
  seek.setAttribute("aria-valuetext", stamp + " / 0:32");
  document.querySelector("#wave").style.setProperty("--progress", (seconds / 32 * 100) + "%");
}

function renderPlaying(playing) {
  document.body.classList.toggle("playing", playing);
  for (const button of playButtons) {
    button.setAttribute("aria-label", playing ? "暂停余光" : "试听余光");
  }
  document.querySelector("[data-play-label]").textContent = playing ? "暂停《余光》" : "试听《余光》";
}

function soundFor(key) {
  if (sounds.has(key)) return sounds.get(key);
  const audio = new Audio();
  audio.preload = "none";
  audio.src = "./assets/afterglow" + (key === "flat" ? "" : "-" + key) + ".mp3";
  audio.addEventListener("timeupdate", () => {
    if (key === selectedPreset && !audio.paused) renderPosition(Math.min(audio.currentTime, 32));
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
    audio.currentTime = currentPosition >= 32 ? 0 : currentPosition;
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
    renderPosition(Math.min(audio.currentTime, 32));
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
    if (previous && !previous.paused) renderPosition(Math.min(previous.currentTime, 32));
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
