# EpubImageConverter のアイコン(EpubImageConverter\EpubImageConverter.ico)を作る。 使い方: py -3 make-icon.py <出力フォルダ>
# ひらいた本(左のページが絵・右のページが文字)に、右下の「⇄」バッジ(EPUB と画像を行き来するイメージ)。ZipTool のアイコンと同じ絵柄。
import sys
from PIL import Image, ImageChops, ImageDraw, ImageFilter

S = 1024  # 大きく描いて縮める(輪郭がなめらかになる)
OUTLINE = (62, 78, 128, 255)   # 輪郭は黒でなく、やわらかい青みのグレー
FRAME = (255, 250, 240, 255)
COVER = (196, 140, 226, 255)       # 表紙のうすむらさき
BADGE = (255, 150, 180, 255)       # バッジのピンク
BADGE_HI = (255, 206, 222, 255)
PAGE = (255, 252, 244, 255)


def vgrad(box, top, bottom):
    x0, y0, x1, y1 = box
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    px = img.load()
    for y in range(y0, y1):
        t = (y - y0) / max(1, (y1 - y0 - 1))
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        for x in range(x0, x1):
            px[x, y] = c
    return img


def sparkle(d, cx, cy, r, fill):
    k = r * 0.28
    d.polygon([(cx, cy - r), (cx + k, cy - k), (cx + r, cy), (cx + k, cy + k),
               (cx, cy + r), (cx - k, cy + k), (cx - r, cy), (cx - k, cy - k)], fill=fill)


def arrow(d, x0, x1, y, pointing_right, fill):
    """太い横向きの矢印(軸+三角)。"""
    h = 30      # 軸の半分の太さ
    head = 74   # 三角の半分の高さ
    hl = 80     # 三角の長さ
    if pointing_right:
        d.rounded_rectangle((x0, y - h, x1 - hl + 20, y + h), radius=h, fill=fill)
        d.polygon([(x1 - hl, y - head), (x1, y), (x1 - hl, y + head)], fill=fill)
    else:
        d.rounded_rectangle((x0 + hl - 20, y - h, x1, y + h), radius=h, fill=fill)
        d.polygon([(x0 + hl, y - head), (x0, y), (x0 + hl, y + head)], fill=fill)


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # 地面のやわらかい影
    sh = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(sh).ellipse((140, 860, 884, 980), fill=(70, 60, 110, 70))
    img.alpha_composite(sh.filter(ImageFilter.GaussianBlur(18)))
    d = ImageDraw.Draw(img)

    # 表紙(ひらいた本の下地)
    d.rounded_rectangle((70, 200, 954, 850), radius=100, fill=OUTLINE)
    d.rounded_rectangle((84, 214, 940, 836), radius=88, fill=COVER)
    d.rounded_rectangle((110, 232, 914, 300), radius=40, fill=(222, 178, 244, 255))

    # 左右のページ(外側だけ丸く、まんなかの綴じ目で合わさる)
    d.rounded_rectangle((120, 250, 520, 800), radius=70, fill=OUTLINE, corners=(True, False, False, True))
    d.rounded_rectangle((504, 250, 904, 800), radius=70, fill=OUTLINE, corners=(False, True, True, False))
    d.rounded_rectangle((134, 264, 516, 786), radius=58, fill=PAGE, corners=(True, False, False, True))
    d.rounded_rectangle((508, 264, 890, 786), radius=58, fill=PAGE, corners=(False, True, True, False))
    # 綴じ目のかげ
    for i, a in enumerate((60, 40, 22)):
        d.rectangle((512 - 26 + i * 8, 264, 512 + 26 - i * 8, 786), fill=(200, 170, 215, a))
    d.rectangle((508, 252, 516, 798), fill=OUTLINE)

    # 左のページ: 絵(空・太陽・山)
    pic_box = (176, 316, 468, 560)
    sky = vgrad(pic_box, (120, 196, 255), (200, 238, 255))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle(pic_box, radius=36, fill=255)
    img.paste(sky, (0, 0), mask)
    scene = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(scene)
    sd.ellipse((372, 340, 442, 410), fill=(255, 220, 100, 255))
    sd.polygon([(150, 600), (268, 408), (396, 600)], fill=(98, 190, 160, 255))
    sd.polygon([(290, 600), (390, 462), (500, 600)], fill=(70, 160, 140, 255))
    scene.putalpha(ImageChops.multiply(scene.split()[3], mask))
    img.alpha_composite(scene)
    d = ImageDraw.Draw(img)
    d.rounded_rectangle(pic_box, radius=36, outline=OUTLINE, width=10)
    # 絵の下の文字
    for y, x1 in ((606, 468), (650, 440), (694, 468)):
        d.rounded_rectangle((176, y, x1, y + 22), radius=11, fill=(214, 196, 226, 255))

    # 右のページ: 見出しと文字の行
    d.rounded_rectangle((552, 320, 664, 358), radius=19, fill=(170, 120, 210, 255))
    for i, x1 in enumerate((846, 846, 800, 846, 846, 780)):
        y = 396 + i * 44
        d.rounded_rectangle((552, y, x1, y + 22), radius=11, fill=(214, 196, 226, 255))

    # しおり(赤いリボン)
    d.polygon([(690, 250), (770, 250), (770, 372), (730, 340), (690, 372)], fill=(255, 120, 130, 255), outline=OUTLINE)

    # ⇄ バッジ(右下。ピンクの丸に、白い矢印が右向きと左向きの2本)
    bx, by, br = 770, 752, 190
    d.ellipse((bx - br - 14, by - br - 14, bx + br + 14, by + br + 14), fill=OUTLINE)
    d.ellipse((bx - br, by - br, bx + br, by + br), fill=BADGE)
    d.ellipse((bx - br + 26, by - br + 22, bx + br - 26, by + 10), fill=BADGE_HI)
    arrow(d, bx - 120, bx + 120, by - 52, True, (255, 255, 255, 255))
    arrow(d, bx - 120, bx + 120, by + 56, False, (255, 255, 255, 255))

    # きらきら
    sparkle(d, 905, 130, 58, (255, 236, 130, 255))
    sparkle(d, 110, 130, 38, (255, 255, 255, 255))
    sparkle(d, 50, 560, 28, (255, 255, 255, 255))

    # 余白を切り詰めて、アイコンいっぱいに広げる(エクスプローラの小さい表示でも大きく見える)
    bbox = img.split()[3].point(lambda a: 255 if a > 40 else 0).getbbox()
    cx0, cy0 = (bbox[0] + bbox[2]) // 2, (bbox[1] + bbox[3]) // 2
    half = max(bbox[2] - bbox[0], bbox[3] - bbox[1]) // 2 + 10
    out = Image.new("RGBA", (half * 2, half * 2), (0, 0, 0, 0))
    out.paste(img, (half - cx0, half - cy0))
    return out.resize((S, S), Image.LANCZOS)


if __name__ == "__main__":
    out = sys.argv[1]
    base = draw()
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    base.resize((256, 256), Image.LANCZOS).save(
        out + "/EpubImageConverter.ico", format="ICO", sizes=[(s, s) for s in sizes])
    base.resize((512, 512), Image.LANCZOS).save(out + "/EpubImageConverter-preview.png")
    for s in (16, 32):
        base.resize((s, s), Image.LANCZOS).resize((s * 8, s * 8), Image.NEAREST).save(out + "/EpubImageConverter-%d.png" % s)
