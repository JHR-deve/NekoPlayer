"""Render the original instrumental Tidal Line and the website's three matched EQ prints.

Run with Python (NumPy, SciPy and Pillow) and ffmpeg on PATH.
Rhythm values in the score are quarter-note beats in 4/4.
"""
import json
import math
import subprocess
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy import signal
from scipy.io import wavfile
from cover_art import artwork

RATE = 44100
BPM = 100
BEAT = 60 / BPM
DURATION = 90
ASSETS = Path(__file__).resolve().parents[2] / "website" / "assets"
rng = np.random.default_rng(6031)
mix = np.zeros((RATE * DURATION, 2), dtype=np.float32)
room_send = np.zeros_like(mix)
echo_send = np.zeros_like(mix)

# Bass note and keyboard voicing, written from the bottom up.
chords = {
    "D": (38, [54, 57, 61, 64, 69]), "Ac": (37, [52, 57, 59, 64, 69]),
    "Bm": (35, [50, 57, 61, 66, 69]), "G": (31, [54, 57, 59, 62, 69]),
    "Em": (40, [55, 59, 62, 66, 71]), "Df": (30, [50, 57, 61, 64, 69]),
    "Fs": (30, [52, 58, 61, 64, 68]), "A": (33, [55, 59, 61, 64, 66]),
    "Fm": (30, [52, 57, 61, 66, 68]), "Gm": (31, [53, 58, 62, 64, 69]),
}
intro = ["D","Ac","Bm","G"]
verse = ["Bm","G","D","Ac","Em","G","Df","Fs"]
chorus = ["G","A","Fm","Bm","Em","A","D","Df"]
bridge = ["G","Gm","D","A"]
coda = ["Em","Gm","D","D"]
form = intro + verse + chorus + bridge + chorus + coda

# The pickup G-A-F# and its displaced answer recur in the verse and final refrain.
# Each tuple is (entrance, MIDI pitch, held beats); rests are written into the gaps.
verse_line = [
    [(0.5,66,.65),(1.25,69,.4),(2,73,1.15),(3.5,71,.38)],
    [(0,69,1.35),(1.75,66,.55),(2.5,62,1.05)],
    [(0.5,64,.35),(1,66,.55),(1.75,69,1.25),(3.5,73,.32)],
    [(0,71,1.3),(1.75,69,.5),(2.5,64,1.0)],
    [(0.25,67,.7),(1.25,71,.48),(2,74,.9),(3.25,73,.48)],
    [(0,71,.8),(1.25,69,.45),(2,66,1.45)],
    [(0.5,64,.42),(1,66,.55),(1.75,69,.85),(3,66,.62)],
    [(0,68,.68),(1,70,.48),(1.75,73,1.0),(3.25,71,.45)],
]
chorus_line = [
    [(0,74,1.4),(1.75,73,.42),(2.5,71,.65),(3.35,69,.4)],
    [(0,73,.9),(1.25,76,1.15),(3,73,.62)],
    [(0,69,.6),(1,73,.55),(1.75,76,.9),(3,78,.65)],
    [(0,78,1.45),(1.75,76,.42),(2.5,74,1.12)],
    [(0,79,1.15),(1.5,78,.55),(2.25,74,.64),(3.25,71,.5)],
    [(0,73,.85),(1.25,76,.6),(2,73,.85),(3.25,69,.48)],
    [(0,74,1.6),(2,73,.42),(2.75,69,.6),(3.5,66,.35)],
    [(0,69,1.22),(1.75,66,.6),(2.75,64,.52),(3.5,66,.35)],
]

def timeline(seconds):
    return np.arange(round(RATE * seconds)) / RATE

def put(at, voice, level, pan=0, room=.12, echo=0):
    start = max(0, round(at * RATE))
    count = min(len(voice), len(mix) - start)
    if count <= 0:
        return
    angle = (pan + 1) * math.pi / 4
    stereo = voice[:count,None] * (level * np.array([math.cos(angle),math.sin(angle)]))
    span = slice(start,start + count)
    mix[span] += stereo
    room_send[span] += room * stereo
    echo_send[span] += echo * stereo

def tone(pitch):
    return 440 * 2 ** ((pitch - 69) / 12)

def release(t, hold, rate):
    return np.exp(-rate * np.maximum(t - hold, 0))

def keys(at, pitch, hold, volume, pan):
    t = timeline(hold + .58)
    p = 2 * np.pi * tone(pitch) * t
    tine = np.sin(p + 1.8 * np.exp(-4.8*t) * np.sin(2*p))
    body = .16 * np.sin(2.003*p) * np.exp(-2*t)
    mallet = .11 * np.sin(7.01*p) * np.exp(-27*t)
    env = (1-np.exp(-230*t)) * np.exp(-1.45*t) * release(t,hold,13)
    tremolo = .94 + .06 * np.sin(2*np.pi*3.7*(at+t))
    put(at, (tine+body+mallet)*env*tremolo,volume,pan,.26,.04)

def pluck(at, pitch, hold, volume, halo=False):
    # A picked, slightly bending lead. Upper partials decay before the fundamental.
    t = timeline(hold + .48)
    vibrato = .0024 * np.minimum(1,t/.27) * np.sin(2*np.pi*5.15*t)
    frequency = tone(pitch) * (1 - .012*np.exp(-52*t) + vibrato)
    p = 2*np.pi * np.cumsum(frequency) / RATE
    wave = sum(a*np.sin(h*p + .14*h)*np.exp(-h*.55*t)
               for h,a in [(1,.85),(2,.37),(3,.29),(4,.09),(5,.12),(7,.045)])
    pick = signal.sosfilt(signal.butter(2,[1450,5600],btype="bandpass",fs=RATE,output="sos"),
                          rng.normal(0,1,len(t))) * np.exp(-145*t)
    env = (1-np.exp(-245*t)) * release(t,hold,18)
    put(at,(wave+.055*pick)*env,volume,.11,.28,.23)
    if halo:
        bell = np.sin(2*p + .45*np.exp(-5*t)*np.sin(4*p))
        put(at+.013,bell*env*np.exp(-3.2*t),volume*.18,-.42,.40,.12)

def bass(at, pitch, hold, level):
    t = timeline(hold + .12)
    p = 2*np.pi*tone(pitch)*(t + .00013*(1-np.exp(-62*t)))
    voice = np.sin(p) + .39*np.exp(-4*t)*np.sin(2*p) + .17*np.exp(-8*t)*np.sin(3*p)
    env = (1-np.exp(-100*t)) * np.exp(-1.15*t) * release(t,hold,55)
    put(at,voice*env,level,-.025,.025)

def pad(at, notes, hold, level):
    t = timeline(hold + .85)
    env = np.minimum(1,t/.32) * release(t,hold,5.8)
    for i,pitch in enumerate(notes):
        p = 2*np.pi*tone(pitch)*t
        voice = np.sin(p+.19*np.sin(2*p))+.58*np.sin(1.0022*p+.7)
        put(at,voice*env,level,(-1)**i*.61,.35)

def drum(at, kind, level):
    length, band, decay, pan = {
        "kick": (.52,[1500,3200],83,0), "snare": (.29,[850,8500],17,.08),
        "rim": (.14,[1450,4800],65,.19), "hat": (.13,[6500,15500],61,-.34),
        "open": (.38,[5600,14500],13,-.3), "shaker": (.13,[3700,11600],37,.43),
        "splash": (1.45,[4400,14500],3.3,.35)
    }[kind]
    t = timeline(length)
    noise = signal.sosfilt(signal.butter(2,band,btype="bandpass",fs=RATE,output="sos"),
                           rng.normal(0,1,len(t)))
    voice = noise * np.exp(-decay*t)
    if kind == "kick":
        phase = 2*np.pi*(45*t+1.55*(1-np.exp(-37*t)))
        voice = np.sin(phase)*np.exp(-10*t)+.09*voice
    elif kind in ("snare","rim"):
        voice += np.sin(2*np.pi*(184*t+.32*(1-np.exp(-55*t))))*np.exp(-28*t)*.7
        voice += .23*np.sin(2*np.pi*325*t)*np.exp(-39*t)
    elif kind == "shaker":
        voice *= np.minimum(1,t/.017)
    put(at,voice*(1-np.exp(-650*t))*release(t,length-.025,150),
        level,pan,.04 if kind=="kick" else .16)

def arrange():
    for bar,name in enumerate(form):
        root,voices = chords[name]
        start = bar*4*BEAT
        refrain = 12 <= bar < 20 or 24 <= bar < 32
        sparse = bar < 4 or 20 <= bar < 24 or bar >= 32
        last = bar == 35
        # Voicings roll across the stereo field like a two-handed electric piano part.
        comp = [(0,3.1,1)] if sparse else [(0,1.05,1),(1.6,.55,.68),(2.75,.82,.85)]
        if bar % 4 == 3 and not sparse:
            comp = [(0,1.55,1),(2.5,.65,.75)]
        for beat,hold,velocity in comp:
            for i,note in enumerate(voices):
                keys(start+beat*BEAT+i*.012,note,hold*BEAT,.095*velocity*rng.uniform(.88,1.05),
                     -.45+i*.145)
        if refrain or sparse:
            pad(start,voices[:4],(3.8 if last else 3.3)*BEAT,.018 if refrain else .012)
        bassline = [(0,root,2.7,1)] if sparse else [
            (0,root,.83,1),(1.5,root+12,.35,.72),(2,root+7,.64,.86),
            (3.25,root+12,.32,.68),(3.7,chords[form[(bar+1)%len(form)]][0]-1,.21,.56)]
        for offset,pitch,hold,velocity in bassline:
            bass(start+offset*BEAT+.01,pitch,hold*BEAT,velocity*.28)
        if 4 <= bar < 12:
            melody = verse_line[bar-4]
        elif refrain:
            melody = chorus_line[(bar-12)%8 if bar<20 else bar-24]
        elif bar < 4:
            melody = [[(1.5,69,.65),(2.5,73,.95)],[(.5,71,1.2),(2.5,64,.8)],
                      [(1.5,66,.65),(2.5,69,.9)],[(.5,67,.7),(2,66,1.1)]][bar]
        elif bar < 24:
            melody = [[(.5,71,1.5),(2.75,69,.65)],[(.5,70,1.4),(2.75,67,.7)],
                      [(0,66,1.5),(2.5,69,1)],[(.5,71,.8),(2,73,.9),(3.5,76,.35)]][bar-20]
        else:
            melody = [[(0,71,1.4),(2,67,.8)],[(.5,70,1.1),(2,67,1)],
                      [(0,66,1.45),(2,64,.7),(3,61,.65)],[(0,62,2.8)]][bar-32]
        for i,(offset,pitch,hold) in enumerate(melody):
            pluck(start+offset*BEAT+rng.uniform(.001,.014),pitch,hold*BEAT,
                  (.22 if refrain else .19) * (1 if i==0 else rng.uniform(.85,1.03)),refrain)
        if 24 <= bar < 32:
            # A higher answering voice fills the empty space after the main phrase.
            keys(start+3.58*BEAT,voices[-1]+12,.29,.052,-.6)
        if not sparse:
            for offset in ([0,1.55,2.5,3.55] if refrain and bar%2 else [0,1.75,2.5]):
                drum(start+offset*BEAT,"kick",.46 if offset==0 else .33)
            for offset in [1,3]:
                drum(start+offset*BEAT+.018,"snare" if refrain else "rim",.23 if refrain else .19)
            if bar%2:
                drum(start+2.79*BEAT,"snare",.055)
            for step in range(8):
                offbeat = step%2
                drum(start+(step*.5+.045*offbeat)*BEAT+rng.uniform(0,.006),
                     "open" if step==7 and bar%2 else "hat",(.094 if offbeat else .062)*rng.uniform(.78,1.06))
            if refrain:
                for beat in [.27,.79,1.27,1.79,2.27,2.79,3.27,3.79]:
                    drum(start+beat*BEAT,"shaker",rng.uniform(.035,.067))
        elif bar in (2,3,22,23,32,33):
            for beat in [.56,1.55,2.55,3.55]:
                drum(start+beat*BEAT,"shaker",.048)
        if bar in (3,11,23,31):
            for i,beat in enumerate([3.0,3.52,3.76]):
                drum(start+beat*BEAT,"rim",.08+.043*i)
        if bar in (4,12,24,32):
            drum(start,"splash",.16)

def finish_mix():
    for n in range(1,5):
        offset = round(.75*BEAT*RATE*n)
        mix[offset:] += echo_send[:-offset,::(-1 if n%2 else 1)] * .53**(n-1)
    for channel in range(2):
        t = timeline(1.85)
        impulse = rng.normal(0,1,len(t))*np.exp(-4.6*t)*np.minimum(1,t/.035)
        impulse[:int(.022*RATE)] = 0
        impulse = signal.sosfilt(signal.butter(2,[240,5400],btype="bandpass",fs=RATE,output="sos"),impulse)
        impulse /= np.linalg.norm(impulse)
        mix[:,channel] += .75 * signal.oaconvolve(room_send[:,channel],impulse,mode="full")[:len(mix)]
    highpass = signal.butter(2,27,btype="highpass",fs=RATE,output="sos")
    master = np.tanh(1.25 * signal.sosfilt(highpass,mix,axis=0))
    master *= .86 / np.max(np.abs(master))
    master[-RATE:] *= np.linspace(1,0,RATE)[:,None]
    return master.astype(np.float32)

def export(master):
    curves = {"flat":[0]*10, "rock":[4,3,2,1,-.5,-1,0,2,4,5],
              "electronic":[3,2,0,-1,-.5,1,2,3,4,5]}
    freq = [32,64,125,250,500,1000,2000,4000,8000,16000]
    with tempfile.TemporaryDirectory() as staging:
        wav = Path(staging)/"mix.wav"
        wavfile.write(wav,RATE,master)
        renders = []
        for name,gains in curves.items():
            eq = ",".join(f"equalizer=f={f}:width_type=q:w=1:g={g}" for f,g in zip(freq,gains) if g) or "anull"
            measure = subprocess.run(["ffmpeg","-hide_banner","-i",str(wav),"-af",eq+",loudnorm=print_format=json","-f","null","-"],
                                     capture_output=True,text=True,check=True)
            stats, _ = json.JSONDecoder().raw_decode(measure.stderr[measure.stderr.rindex("{"):])
            renders.append((name,eq,float(stats["input_i"]),float(stats["input_tp"])))
        target = min([-15.0]+[loudness-1.8-peak for _,_,loudness,peak in renders])
        for name,eq,loudness,_ in renders:
            suffix = "" if name=="flat" else "-"+name
            subprocess.run(["ffmpeg","-v","error","-y","-i",str(wav),"-af",f"{eq},volume={target-loudness:.2f}dB",
                            "-c:a","libmp3lame","-q:a","2","-metadata","title=Tidal Line",
                            str(ASSETS/f"tidal-line{suffix}.mp3")],check=True)
    levels = np.array([np.sqrt(np.mean(part**2)) for part in np.array_split(master,188)])
    image = Image.new("RGBA",(1128,68))
    draw = ImageDraw.Draw(image)
    for i,level in enumerate(levels):
        h = round(2+30*(level/levels.max())**.8)
        draw.rounded_rectangle((6*i,34-h,6*i+3,34+h),radius=1,fill="white")
    image.save(ASSETS/"tidal-line-wave.png",optimize=True)

if __name__ == "__main__":
    arrange()
    master = finish_mix()
    artwork(master, RATE, ASSETS)
    export(master)
