# ZipTool のアイコン(ZipTool\ZipTool.ico)を作る。 使い方: py -3 make-icon.py <出力フォルダ>
# まるっこくてふわふわした宝箱(中身を大事にしまう=圧縮のイメージ)。ふたの合わせ目にジッパーの歯が並ぶ。
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024  # 大きく描いて縮める(輪郭がなめらかになる)
OUTLINE = (112, 66, 52, 255)   # 輪郭はこげ茶でなく、やわらかい赤茶
GOLD = (255, 214, 92, 255)
GOLD_HI = (255, 240, 170, 255)
GOLD_LO = (233, 168, 44, 255)


def vgrad(top, bottom):
    img = Image.new("RGBA", (S, S))
    px = img.load()
    for y in range(S):
        t = y / (S - 1)
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        for x in range(S):
            px[x, y] = c
    return img


def shape_mask(draw_fn):
    m = Image.new("L", (S, S), 0)
    draw_fn(ImageDraw.Draw(m))
    return m


def sparkle(d, cx, cy, r, fill):
    k = r * 0.28
    d.polygon([(cx, cy - r), (cx + k, cy - k), (cx + r, cy), (cx + k, cy + k),
               (cx, cy + r), (cx - k, cy + k), (cx - r, cy), (cx - k, cy - k)], fill=fill)


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # 地面のやわらかい影
    sh = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(sh).ellipse((130, 850, 894, 975), fill=(120, 80, 90, 80))
    img.alpha_composite(sh.filter(ImageFilter.GaussianBlur(18)))

    wood = vgrad((255, 196, 140), (240, 144, 96))      # 桃色がかった木
    wood_lid = vgrad((255, 214, 160), (248, 164, 112))

    # 外形をひとまわり大きく塗って輪郭にする
    def body_shape(grow):
        return lambda d: d.rounded_rectangle((150 - grow, 465 - grow, 874 + grow, 880 + grow), radius=110 + grow, fill=255)

    def lid_shape(grow):
        return lambda d: d.rounded_rectangle((140 - grow, 190 - grow, 884 + grow, 505), radius=250 + grow, fill=255, corners=(True, True, False, False))

    for grow in (14,):
        img.paste(Image.new("RGBA", (S, S), OUTLINE), (0, 0), shape_mask(body_shape(grow)))
        img.paste(Image.new("RGBA", (S, S), OUTLINE), (0, 0), shape_mask(lid_shape(grow)))

    img.paste(wood, (0, 0), shape_mask(body_shape(0)))
    img.paste(wood_lid, (0, 0), shape_mask(lid_shape(0)))
    d = ImageDraw.Draw(img)

    # 本体と、ふたの境目(ふたの下の影)
    d.rounded_rectangle((150, 485, 874, 565), radius=40, fill=(222, 128, 88, 255))

    # ふたと本体の合わせ目に、金のバンド+ジッパーの歯
    d.rounded_rectangle((104, 465, 920, 565), radius=50, fill=GOLD, outline=OUTLINE, width=14)
    d.rounded_rectangle((130, 477, 894, 503), radius=13, fill=GOLD_HI)
    x, up = 160, True
    while x < 850:
        y0 = 515 if up else 529
        d.rounded_rectangle((x, y0, x + 34, y0 + 30), radius=10, fill=GOLD_LO)
        up = not up
        x += 44

    # たて向きの金のバンド(ふた・本体)
    for bx in (250, 774):
        d.rounded_rectangle((bx - 44, 265, bx + 44, 470), radius=30, fill=GOLD, outline=OUTLINE, width=12)
        d.rounded_rectangle((bx - 44, 565, bx + 44, 868), radius=30, fill=GOLD, outline=OUTLINE, width=12)
        d.rounded_rectangle((bx - 28, 285, bx - 10, 445), radius=9, fill=GOLD_HI)
    # ふたのバンドが輪郭を越えないように、ふたの外形でもう一度縁取り(下は平らで、金のバンドの下に隠れる)
    d.rounded_rectangle((140, 190, 884, 505), radius=250, outline=OUTLINE, width=14, corners=(True, True, False, False))

    # まんなかの鍵まわり(丸い金のプレート+鍵穴)。小さいサイズでも見えるよう大きめ
    cx, cy = 512, 537
    d.ellipse((cx - 150, cy - 150, cx + 150, cy + 150), fill=GOLD, outline=OUTLINE, width=16)
    d.ellipse((cx - 108, cy - 116, cx + 108, cy + 62), fill=GOLD_HI)
    d.ellipse((cx - 56, cy - 78, cx + 56, cy + 28), fill=OUTLINE)
    d.polygon([(cx - 30, cy), (cx + 30, cy), (cx + 46, cy + 100), (cx - 46, cy + 100)], fill=OUTLINE)

    # ふたのツヤ(ふわっとした白いハイライト)
    d.rounded_rectangle((340, 232, 690, 280), radius=25, fill=(255, 244, 232, 190))
    d.ellipse((188, 310, 234, 380), fill=(255, 244, 232, 170))

    # ほっぺ(ふんわり感)
    for hx in (330, 694):
        d.ellipse((hx - 56, 710, hx + 56, 780), fill=(255, 150, 160, 120))

    # きらきら
    sparkle(d, 880, 150, 62, (255, 236, 130, 255))
    sparkle(d, 150, 130, 40, (255, 255, 255, 255))
    sparkle(d, 935, 300, 30, (255, 255, 255, 255))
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
        out + "/ZipTool.ico", format="ICO", sizes=[(s, s) for s in sizes])
    base.resize((512, 512), Image.LANCZOS).save(out + "/ZipTool-preview.png")
    for s in (16, 32):
        base.resize((s, s), Image.LANCZOS).resize((s * 8, s * 8), Image.NEAREST).save(out + "/ZipTool-%d.png" % s)
