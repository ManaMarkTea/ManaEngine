"""Cards a story lays over the picture after it is filmed -- a phone notification sliding down, a text-message bubble
popping in -- drawn sharp with Pillow (the retro filter never touches them) and moved by ffmpeg's overlay."""
from pathlib import Path

STYLES = ("banner", "bubble", "label")
FONT_DIR = Path(__file__).resolve().parents[2] / "Assets" / "Fonts" / "Roboto"
SLIDE = 0.28


def font(weight, size):
    from PIL import ImageFont
    return ImageFont.truetype(str(FONT_DIR / f"Roboto-{weight}.ttf"), size)


def hex_color(value, default):
    value = (value or default).lstrip("#")
    return tuple(int(value[i:i + 2], 16) for i in (0, 2, 4))


def wrapped(draw, text, face, width):
    lines = []
    for paragraph in str(text).split("\n"):
        line = ""
        for word in paragraph.split():
            trial = (line + " " + word).strip()
            if line and draw.textlength(trial, font=face) > width:
                lines.append(line)
                line = word
            else:
                line = trial
        lines.append(line)
    return lines


def render(card, width, path):
    """Draws one card to a transparent PNG about the given picture width; returns (card width, card height)."""
    from PIL import Image, ImageDraw
    style = card.get("style", "banner")
    unit = width / 100
    probe = ImageDraw.Draw(Image.new("RGBA", (1, 1)))
    if style == "banner":
        w = round(92 * unit)
        pad, icon = round(4 * unit), round(11.5 * unit)
        app_font, title_font, body_font = font("Medium", round(3.7 * unit)), font("Bold", round(4.8 * unit)), font("Regular", round(4.5 * unit))
        text_left = pad * 2 + icon
        body = wrapped(probe, card.get("text", ""), body_font, w - text_left - pad)
        line = round(6 * unit)
        h = pad * 2 + round(5.2 * unit) + line * (1 + len(body))
        image = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        draw.rounded_rectangle((0, 0, w - 1, h - 1), radius=round(5.5 * unit), fill=(246, 246, 248, 240))
        color = hex_color(card.get("color"), "#3a7bd5")
        draw.rounded_rectangle((pad, pad, pad + icon, pad + icon), radius=round(2.8 * unit), fill=color)
        letter = (card.get("icon") or card.get("app") or "!")[:1].upper()
        draw.text((pad + icon / 2, pad + icon / 2), letter, font=font("Bold", round(6.6 * unit)), fill="white", anchor="mm")
        draw.text((text_left, pad), str(card.get("app", "Messages")).upper(), font=app_font, fill=(120, 120, 128))
        draw.text((w - pad, pad), card.get("when", "now"), font=app_font, fill=(150, 150, 158), anchor="ra")
        y = pad + round(5.2 * unit)
        draw.text((text_left, y), card.get("title", ""), font=title_font, fill=(20, 20, 24))
        for number, text in enumerate(body):
            draw.text((text_left, y + line * (number + 1)), text, font=body_font, fill=(50, 50, 58))
    elif style == "bubble":
        mine = card.get("side", "right") == "right"
        face = font("Regular", round(5.6 * unit))
        lines = wrapped(probe, card.get("text", ""), face, 70 * unit)
        pad, line = round(4 * unit), round(7.2 * unit)
        text_w = max(probe.textlength(text, font=face) for text in lines)
        sender = None
        if not mine:
            sender = card.get("from")
        top = 0
        if sender:
            top = round(5.4 * unit)
        w, h = round(text_w + pad * 2), top + pad * 2 + line * len(lines) - round(1.5 * unit)
        image = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        fill, ink = hex_color(card.get("color"), "#e5e5ea"), (20, 20, 24)
        if mine:
            fill, ink = hex_color(card.get("color"), "#1f8bff"), (255, 255, 255)
        if sender:
            draw.text((pad, 0), sender, font=font("Medium", round(3.8 * unit)), fill=(235, 235, 240))
        draw.rounded_rectangle((0, top, w - 1, h - 1), radius=round(6 * unit), fill=fill + (255,))
        for number, text in enumerate(lines):
            draw.text((pad, top + pad + line * number - round(0.6 * unit)), text, font=face, fill=ink)
    else:
        face = font("Black", round(card.get("size", 7) * unit))
        lines = wrapped(probe, card.get("text", ""), face, 86 * unit)
        line = round(card.get("size", 7) * 1.2 * unit)
        pad = round(2.4 * unit)
        w = round(max(probe.textlength(text, font=face) for text in lines) + pad * 2)
        h = line * len(lines) + pad * 2
        image = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        draw = ImageDraw.Draw(image)
        fill = hex_color(card.get("color"), "#ffd60a")
        draw.rounded_rectangle((0, 0, w - 1, h - 1), radius=round(2.5 * unit), fill=fill + (255,))
        for number, text in enumerate(lines):
            draw.text((w / 2, pad + line * number), text, font=face, fill=hex_color(card.get("ink"), "#111111"), anchor="ma")
    image.save(path)
    return image.size


def overlay(card, index, label, out, seconds, size):
    """The filter graph pieces for one card input (a looped PNG as input [index]) over [label] into [out]."""
    width, height = size
    at = float(card.get("at", 0))
    end = min(seconds, at + float(card.get("seconds", 2.5)))
    style = card.get("style", "banner")
    fade = f"[{index}:v]format=rgba,fade=t=in:st={at:.3f}:d=0.15:alpha=1,fade=t=out:st={max(at, end - 0.2):.3f}:d=0.2:alpha=1[c{index}]"
    y_share = float(card.get("y", {"banner": 0.05, "bubble": 0.3, "label": 0.16}[style]))
    y = f"{y_share * height:.0f}"
    if style == "banner":
        # Slides down from above the frame, and back up as it goes.
        drop = f"min(1\\,max(0\\,(t-{at:.3f})/{SLIDE}))*min(1\\,max(0\\,({end:.3f}-t)/{SLIDE}))"
        y = f"{y_share * height:.0f}-(1-{drop})*({y_share * height:.0f}+h)"
    x = "(W-w)/2"
    if style == "bubble":
        if card.get("side", "right") == "right":
            x = f"W-w-{0.05 * width:.0f}"
        else:
            x = f"{0.05 * width:.0f}"
    place = f"[{label}][c{index}]overlay=x='{x}':y='{y}':enable='between(t\\,{at:.3f}\\,{end:.3f})'[{out}]"
    return [fade, place]
