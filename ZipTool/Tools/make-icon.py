# ZipTool のアイコン(ZipTool\ZipTool.ico)を作る。 使い方: py -3 make-icon.py <出力フォルダ>
# 黄色いフォルダの真ん中をジッパーが走り、上に青い引き手が付いている絵。
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024  # 大きく描いて縮める(輪郭がなめらかになる)


def vgrad(size, top, bottom):
    w, h = size
    img = Image.new("RGBA", size)
    px = img.load()
    for y in range(h):
        t = y / max(1, h - 1)
        c = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        for x in range(w):
            px[x, y] = c
    return img


def rounded_mask(size, box, radius):
    m = Image.new("L", size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, radius=radius, fill=255)
    return m


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # やわらかい影
    shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle((90, 240, 950, 930), radius=80, fill=(0, 0, 0, 90))
    img.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(22)))

    d = ImageDraw.Draw(img)
    # フォルダの奥側(濃い橙)とタブ
    d.rounded_rectangle((70, 170, 450, 360), radius=60, fill=(224, 140, 36, 255))
    d.rounded_rectangle((70, 250, 954, 880), radius=70, fill=(224, 140, 36, 255))

    # 手前の面(明るい黄色のグラデーション)
    box = (70, 330, 954, 900)
    front = vgrad((S, S), (255, 222, 120), (255, 178, 62))
    img.paste(front, (0, 0), rounded_mask((S, S), box, 70))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((70, 330, 954, 360), radius=14, fill=(255, 238, 170, 255))  # 上の縁のハイライト

    # ジッパー: 暗い帯と、左右互い違いの歯
    cx = 512
    d.rectangle((cx - 40, 330, cx + 40, 900), fill=(96, 62, 22, 255))
    y, left = 420, True
    while y < 880:
        if left:
            d.rounded_rectangle((cx - 56, y, cx + 4, y + 30), radius=8, fill=(255, 246, 214, 255))
        else:
            d.rounded_rectangle((cx - 4, y, cx + 56, y + 30), radius=8, fill=(255, 246, 214, 255))
        left = not left
        y += 46

    # 引き手(青): 本体 + 輪っか
    d.rounded_rectangle((cx - 78, 300, cx + 78, 470), radius=40, fill=(37, 99, 235, 255))
    d.rounded_rectangle((cx - 78, 300, cx + 78, 360), radius=40, fill=(96, 150, 250, 255))
    d.rounded_rectangle((cx - 44, 440, cx + 44, 640), radius=44, fill=(37, 99, 235, 255))
    d.rounded_rectangle((cx - 20, 500, cx + 20, 600), radius=20, fill=(255, 238, 170, 255))
    d.rounded_rectangle((cx - 20, 500, cx + 20, 600), radius=20, outline=(20, 60, 160, 255), width=6)
    d.rounded_rectangle((cx - 78, 300, cx + 78, 470), radius=40, outline=(20, 60, 160, 255), width=8)
    return img


if __name__ == "__main__":
    out = sys.argv[1]
    base = draw()
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    base.resize((256, 256), Image.LANCZOS).save(
        out + "/ZipTool.ico", format="ICO", sizes=[(s, s) for s in sizes])
    base.resize((512, 512), Image.LANCZOS).save(out + "/ZipTool-preview.png")
    for s in (16, 32):
        base.resize((s, s), Image.LANCZOS).resize((s * 8, s * 8), Image.NEAREST).save(out + "/ZipTool-%d.png" % s)
