"""Create two record sleeves from the score's waveform and stereo image."""
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter


def artwork(master, rate, out: Path):
    size = 900
    rng = np.random.default_rng(735)
    yy, xx = np.mgrid[0:size, 0:size] / size
    section = master[round(12 * rate): round(46 * rate)].mean(axis=1)
    envelope = np.array([np.sqrt(np.mean(chunk**2)) for chunk in np.array_split(section, 120)])
    envelope = np.convolve(np.pad(envelope, (3, 3), mode="edge"), np.ones(7)/7, mode="valid")
    envelope = (envelope - envelope.mean()) / np.ptp(envelope)
    x = np.linspace(-.01, 1.01, 640)

    # The score's envelope bends the engraved sea lines beneath a copper sun.
    sky = np.clip(.38 * xx + .72 * (1 - yy), 0, 1)[..., None]
    grain = rng.normal(0, 2.2, (size, size, 1))
    pixels = np.array([255, 172, 119]) * (1-sky) + np.array([236, 92, 87]) * sky
    sleeve = Image.fromarray(np.uint8(np.clip(pixels+grain, 0, 255)))
    pen = ImageDraw.Draw(sleeve)
    pen.ellipse((size*.395, size*.105, size*.884, size*.593), fill=(255, 217, 151))
    front = np.array([8, 48, 59])
    back = np.array([43, 135, 143])
    for i in range(56):
        depth = i/55
        amp = np.interp((x+.002*i) % 1.0, np.linspace(0,1,len(envelope)), envelope)
        y = (.49+depth*.64 + .073*np.sin(x*6.2+depth*3.8) +
             .055*np.sin(x*12.1-depth*2.1) + .035*amp)
        line = [(round(a*size),round(b*size)) for a,b in zip(x,y)]
        color = tuple(np.uint8(back*(1-depth)+front*depth))
        pen.polygon(line+[(size,size),(0,size)],fill=color)
        pen.line(line,fill=tuple(np.uint8(np.array(color)*.68 + np.array([152,226,202])*.32)),width=2)
    sleeve.save(out/"tidal-sleeve.webp",quality=88,method=6)

    # Short stereo slices from the refrain modulate a field of phase orbits.
    shade = np.clip(.18+.58*xx+.24*yy,0,1)[...,None]
    pixels = np.array([19, 24, 66])*(1-shade)+np.array([80, 57, 134])*shade
    night = Image.fromarray(np.uint8(np.clip(pixels+grain*.55,0,255)))
    lines = Image.new("RGB",night.size)
    draw = ImageDraw.Draw(lines)
    angle = np.linspace(0, 2*np.pi, 720)
    for i in range(100):
        k = i/99
        start = int((29+8*k)*rate)
        seg = master[start:start+4096]
        stereo = seg[:,0]-seg[:,1]
        harmonics = np.abs(np.fft.rfft(stereo*np.hanning(len(seg))))[1:17]
        harmonics /= max(harmonics.sum(),1e-6)
        bend = sum(v*np.cos((j+1)*angle+2.4*k)/(1+.08*j) for j,v in enumerate(harmonics))
        radius = .18+.13*k + .062*np.sin(3*angle+3.8*k)+.024*bend
        px = .5+radius*np.cos(angle)*1.2 + .07*np.sin(angle*2+2*k)
        py = .50+radius*np.sin(angle)*1.1-.075*np.cos(angle)
        color = tuple(np.uint8((1-k)*np.array([113,194,254])+k*np.array([251,151,187])))
        draw.line(list(zip(np.int32(px*size),np.int32(py*size))),fill=color,width=2)
    mask = lines.convert("L")
    glow = Image.composite(lines.filter(ImageFilter.GaussianBlur(5)),night,mask.filter(ImageFilter.GaussianBlur(8)))
    Image.composite(lines,glow,mask.point(lambda v: min(255,v*2))).save(out/"phase-sleeve.webp",quality=88,method=6)
