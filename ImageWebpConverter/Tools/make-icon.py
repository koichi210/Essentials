# ImageWebpConverter のアイコン(ImageWebpConverter\ImageWebpConverter.ico)を作る。 使い方: py -3 make-icon.py <出力フォルダ>
# まるっこい写真フレーム(空・太陽・山)に、右下の「⇄」バッジ(PNG/JPEG と WebP を行き来するイメージ)。ZipTool のアイコンと同じ絵柄。
import sys
from PIL import Image, ImageChops, ImageDraw, ImageFilter

S = 1024  # 大きく描いて縮める(輪郭がなめらかになる)
OUTLINE = (62, 78, 128, 255)   # 輪郭は黒でなく、やわらかい青みのグレー
FRAME = (255, 250, 240, 255)
MINT = (120, 214, 190, 255)
MINT_HI = (190, 242, 226, 255)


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
    ImageDraw.Draw(sh).ellipse((140, 870, 884, 985), fill=(70, 90, 120, 70))
    img.alpha_composite(sh.filter(ImageFilter.GaussianBlur(18)))
    d = ImageDraw.Draw(img)

    # 写真フレーム(輪郭→クリーム色の台紙)
    d.rounded_rectangle((100, 130, 924, 850), radius=130, fill=OUTLINE)
    d.rounded_rectangle((114, 144, 910, 836), radius=118, fill=FRAME)

    # 絵の部分(空のグラデーションを角丸でくり抜く)
    pic_box = (184, 214, 840, 700)
    sky = vgrad(pic_box, (120, 196, 255), (200, 238, 255))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle(pic_box, radius=70, fill=255)
    img.paste(sky, (0, 0), mask)
    d = ImageDraw.Draw(img)

    # 太陽・くも・山(絵の中だけに収まるよう、いったん別レイヤーに描いてマスクする)
    scene = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(scene)
    sd.ellipse((590, 262, 760, 432), fill=(255, 220, 100, 255))
    sd.ellipse((612, 284, 738, 410), fill=(255, 238, 160, 255))
    for cx, cy, r in ((290, 330, 44), (346, 316, 56), (408, 336, 42)):
        sd.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(255, 255, 255, 235))
    sd.rounded_rectangle((290, 332, 408, 380), radius=24, fill=(255, 255, 255, 235))
    sd.polygon([(150, 760), (360, 440), (590, 760)], fill=(98, 190, 160, 255))
    sd.polygon([(360, 760), (590, 500), (860, 760)], fill=(70, 160, 140, 255))
    sd.polygon([(590, 500), (640, 560), (590, 548), (548, 570)], fill=(235, 250, 245, 255))
    sd.polygon([(360, 440), (405, 500), (360, 490), (318, 508)], fill=(235, 250, 245, 255))
    scene.putalpha(ImageChops.multiply(scene.split()[3], mask))  # 絵の角丸の外にはみ出さない
    img.alpha_composite(scene)
    d = ImageDraw.Draw(img)
    d.rounded_rectangle(pic_box, radius=70, outline=OUTLINE, width=14)

    # フレームのツヤとほっぺ
    d.rounded_rectangle((200, 160, 560, 192), radius=16, fill=(255, 255, 255, 200))
    d.ellipse((190, 730, 290, 800), fill=(255, 170, 175, 130))

    # ⇄ バッジ(右下。ミントの丸に、白い矢印が右向きと左向きの2本)
    bx, by, br = 770, 752, 190
    d.ellipse((bx - br - 14, by - br - 14, bx + br + 14, by + br + 14), fill=OUTLINE)
    d.ellipse((bx - br, by - br, bx + br, by + br), fill=MINT)
    d.ellipse((bx - br + 26, by - br + 22, bx + br - 26, by + 10), fill=MINT_HI)
    arrow(d, bx - 120, bx + 120, by - 52, True, (255, 255, 255, 255))
    arrow(d, bx - 120, bx + 120, by + 56, False, (255, 255, 255, 255))

    # きらきら
    sparkle(d, 905, 120, 58, (255, 236, 130, 255))
    sparkle(d, 120, 110, 38, (255, 255, 255, 255))
    sparkle(d, 60, 560, 28, (255, 255, 255, 255))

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
        out + "/ImageWebpConverter.ico", format="ICO", sizes=[(s, s) for s in sizes])
    base.resize((512, 512), Image.LANCZOS).save(out + "/ImageWebpConverter-preview.png")
    for s in (16, 32):
        base.resize((s, s), Image.LANCZOS).resize((s * 8, s * 8), Image.NEAREST).save(out + "/ImageWebpConverter-%d.png" % s)
