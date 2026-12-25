# アイコンのなかったツールのアイコンを作る。 使い方: py -3 make-icons.py <出力フォルダ> [名前…]
# <名前>.ico(9つの大きさ入り)と、確認用の <名前>.png(256x256)ができる。
import math
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024  # 大きく描いて縮める(輪郭がなめらかになる)
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
WHITE = (255, 255, 255, 255)


def tile(top, bottom):
    """上から下へ色が変わる、角の丸い土台"""
    strip = Image.new("RGBA", (1, S))
    for y in range(S):
        t = y / (S - 1)
        strip.putpixel((0, y), tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((24, 24, S - 24, S - 24), radius=210, fill=255)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    img.paste(strip.resize((S, S)), (0, 0), mask)
    return img


def layer(img, draw_fn, shadow=True):
    """絵を1枚重ねる。shadow なら、下にやわらかい影をつける"""
    top = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    draw_fn(ImageDraw.Draw(top))
    if shadow:
        dark = Image.new("RGBA", (S, S), (0, 0, 0, 0))
        dark.paste((0, 0, 0, 90), (0, 16), top.split()[3])
        img.alpha_composite(dark.filter(ImageFilter.GaussianBlur(16)))
    img.alpha_composite(top)


def line(d, points, width, fill):
    """端と角を丸くした太い線"""
    d.line(points, fill=fill, width=width, joint="curve")
    for x, y in points:
        d.ellipse((x - width / 2, y - width / 2, x + width / 2, y + width / 2), fill=fill)


def polar(cx, cy, r, degree):
    a = math.radians(degree)
    return cx + r * math.cos(a), cy + r * math.sin(a)


def picture(d, box, sky, hill, sun):
    """山と太陽の「写真」(白いふちつき)"""
    x1, y1, x2, y2 = box
    w, h = x2 - x1, y2 - y1
    d.rounded_rectangle(box, radius=int(w * .09), fill=WHITE)
    m = w * .07
    d.rounded_rectangle((x1 + m, y1 + m, x2 - m, y2 - m), radius=int(w * .05), fill=sky)
    r = w * .085
    d.ellipse((x1 + w * .68 - r, y1 + h * .32 - r, x1 + w * .68 + r, y1 + h * .32 + r), fill=sun)
    base = y2 - m
    d.polygon([(x1 + m, base), (x1 + m, y1 + h * .72), (x1 + w * .36, y1 + h * .40), (x1 + w * .60, y1 + h * .70),
               (x1 + w * .72, y1 + h * .58), (x2 - m, y1 + h * .78), (x2 - m, base)], fill=hill)


def magic_circle(d, cx, cy, r, color, width):
    """二重の円に、三角を2つ重ねた星"""
    d.ellipse((cx - r, cy - r, cx + r, cy + r), outline=color, width=width)
    q = r * .80
    d.ellipse((cx - q, cy - q, cx + q, cy + q), outline=color, width=max(1, width // 2))
    for start in (-90, 90):
        p = [polar(cx, cy, q * .97, start + i * 120) for i in range(3)]
        line(d, p + [p[0]], int(width * .8), color)


def save(name, img, folder):
    img.resize((256, 256), Image.LANCZOS).save("%s/%s.ico" % (folder, name), format="ICO", sizes=[(s, s) for s in SIZES])


def run(icons):
    out = sys.argv[1]
    for name in sys.argv[2:] or icons:
        img = icons[name]()
        save(name, img, out)
        img.resize((256, 256), Image.LANCZOS).save("%s/%s.png" % (out, name))


def movie_player():
    img = tile((96, 72, 190), (38, 26, 92))

    def film(d):
        d.rounded_rectangle((120, 230, 904, 794), radius=60, fill=(22, 18, 48, 255))
        for i in range(6):
            x = 176 + i * 121
            for y in (262, 700):
                d.rounded_rectangle((x, y, x + 66, y + 62), radius=16, fill=(236, 232, 255, 255))
    layer(img, film)
    layer(img, lambda d: d.rounded_rectangle((176, 356, 848, 668), radius=30, fill=(120, 196, 255, 255)), False)

    def play(d):
        d.polygon([(420, 330), (420, 694), (730, 512)], fill=WHITE)
        line(d, [(420, 330), (420, 694), (730, 512), (420, 330)], 50, WHITE)
    layer(img, play)
    return img


def duplicate_finder():
    img = tile((255, 170, 92), (226, 92, 54))
    layer(img, lambda d: d.rounded_rectangle((170, 150, 600, 700), radius=50, fill=(255, 226, 196, 255)))

    def front(d):
        d.rounded_rectangle((310, 270, 740, 820), radius=50, fill=WHITE)
        for y in (370, 460, 550):
            d.rounded_rectangle((375, y, 640, y + 40), radius=20, fill=(236, 150, 104, 255))
    layer(img, front)

    def glass(d):
        line(d, [(770, 780), (890, 900)], 90, (92, 48, 40, 255))
        d.ellipse((480, 490, 830, 840), fill=(196, 232, 255, 235), outline=(92, 48, 40, 255), width=52)
        for y in (610, 690):
            d.rounded_rectangle((565, y, 745, y + 36), radius=18, fill=(92, 48, 40, 255))
    layer(img, glass)
    return img


def heif_to_png():
    img = tile((84, 206, 190), (20, 122, 138))
    layer(img, lambda d: picture(d, (110, 130, 640, 600), (150, 210, 255, 255), (70, 160, 120, 255), (255, 214, 92, 255)))
    layer(img, lambda d: picture(d, (400, 440, 914, 896), (255, 196, 160, 255), (190, 96, 120, 255), WHITE))

    def arrow(d):
        d.ellipse((330, 420, 610, 700), fill=(255, 200, 60, 255))
        line(d, [(400, 560), (530, 560)], 46, WHITE)
        line(d, [(478, 492), (546, 560), (478, 628)], 46, WHITE)
    layer(img, arrow)
    return img


def launcher():
    img = tile((92, 168, 255), (40, 78, 200))
    big = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(big)
    d.polygon([(430, 700), (594, 700), (512, 960)], fill=(255, 168, 48, 255))
    d.polygon([(466, 700), (558, 700), (512, 860)], fill=(255, 232, 130, 255))
    d.polygon([(380, 500), (240, 690), (260, 760), (400, 700)], fill=(236, 78, 92, 255))
    d.polygon([(644, 500), (784, 690), (764, 760), (624, 700)], fill=(236, 78, 92, 255))
    d.ellipse((362, 90, 662, 900), fill=WHITE)
    d.rectangle((330, 720, 694, 910), fill=(0, 0, 0, 0))
    d.polygon([(430, 720), (594, 720), (512, 930)], fill=(255, 168, 48, 255))
    d.polygon([(470, 720), (554, 720), (512, 850)], fill=(255, 232, 130, 255))
    d.pieslice((362, 90, 662, 900), 238, 302, fill=(236, 78, 92, 255))
    d.ellipse((422, 360, 602, 540), fill=(70, 130, 230, 255), outline=(40, 60, 130, 255), width=30)
    big = big.rotate(-40, Image.BICUBIC, center=(512, 512))
    dark = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    dark.paste((0, 0, 0, 90), (0, 16), big.split()[3])
    img.alpha_composite(dark.filter(ImageFilter.GaussianBlur(16)))
    img.alpha_composite(big)
    return img


def light_launcher():
    # 通知領域のアイコン(紫の輪に青い星)と同じ絵柄にして、いなずまで「軽くて速い」を足す
    img = tile((250, 250, 255), (214, 218, 250))

    def star(d):
        d.ellipse((110, 110, 914, 914), outline=(106, 76, 216, 255), width=84)
        for start in (-90, 90):
            p = [polar(512, 512, 320, start + i * 120) for i in range(3)]
            line(d, p + [p[0]], 46, (63, 127, 224, 255))
    layer(img, star, False)
    layer(img, lambda d: d.polygon([(560, 270), (370, 560), (500, 560), (450, 770), (660, 460), (525, 460)],
                                   fill=(255, 190, 40, 255), outline=WHITE, width=16))
    return img


def othello():
    img = tile((64, 186, 112), (18, 112, 66))

    def grid(d):
        for p in (512,):
            d.line((p, 60, p, 964), fill=(8, 70, 40, 255), width=26)
            d.line((60, p, 964, p), fill=(8, 70, 40, 255), width=26)
    layer(img, grid, False)
    for x, y, c, hi in ((288, 288, (34, 34, 42, 255), (92, 92, 108, 255)), (736, 288, (248, 248, 250, 255), WHITE),
                        (288, 736, (248, 248, 250, 255), WHITE), (736, 736, (34, 34, 42, 255), (92, 92, 108, 255))):
        def disc(d, x=x, y=y, c=c, hi=hi):
            d.ellipse((x - 172, y - 172, x + 172, y + 172), fill=c)
            d.arc((x - 130, y - 130, x + 130, y + 130), 190, 280, fill=hi, width=26)
        layer(img, disc)
    return img


def step_counter():
    img = tile((70, 86, 120), (28, 34, 60))
    rows = [(0, 330, (120, 210, 255, 255)), (70, 400, (255, 214, 110, 255)), (70, 300, (150, 230, 150, 255)),
            (140, 330, (255, 150, 170, 255)), (0, 200, (120, 210, 255, 255))]

    def code(d):
        for i, (indent, width, color) in enumerate(rows):
            y = 170 + i * 142
            d.rounded_rectangle((120, y, 200, y + 76), radius=30, fill=(120, 132, 170, 255))
            d.rounded_rectangle((260 + indent, y, 260 + indent + width, y + 76), radius=38, fill=color)
    layer(img, code)

    def tally(d):  # 正の字ではなく、数を数える棒(4本に斜めの1本)
        for i in range(4):
            line(d, [(590 + i * 90, 640), (590 + i * 90, 880)], 48, WHITE)
        line(d, [(540, 850), (910, 670)], 48, (255, 120, 90, 255))
    layer(img, tally)
    return img


def claude_office():
    # 箱庭: 斜め上から見た小さな部屋(床・壁・机・画面)
    img = tile((255, 214, 170), (240, 150, 110))

    def room(d):
        d.polygon([(512, 860), (110, 640), (512, 420), (914, 640)], fill=(222, 176, 130, 255))
        d.polygon([(110, 640), (110, 320), (512, 110), (512, 420)], fill=(250, 244, 232, 255))
        d.polygon([(914, 640), (914, 320), (512, 110), (512, 420)], fill=(226, 214, 200, 255))
        d.polygon([(200, 480), (200, 350), (400, 245), (400, 375)], fill=(130, 200, 250, 255))
    layer(img, room)

    def desk(d):
        d.polygon([(512, 740), (320, 636), (512, 532), (704, 636)], fill=(150, 96, 66, 255))
        d.polygon([(320, 636), (512, 740), (512, 800), (320, 696)], fill=(112, 68, 48, 255))
        d.polygon([(704, 636), (512, 740), (512, 800), (704, 696)], fill=(92, 54, 40, 255))
        d.polygon([(430, 610), (430, 430), (640, 545), (640, 725)], fill=(40, 44, 70, 255))
        d.polygon([(454, 598), (454, 470), (616, 559), (616, 687)], fill=(110, 230, 190, 255))
    layer(img, desk)
    return img


def magic_launcher():
    img = tile((58, 34, 120), (16, 10, 48))
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    magic_circle(ImageDraw.Draw(glow), 512, 512, 390, (190, 120, 255, 255), 70)
    img.alpha_composite(glow.filter(ImageFilter.GaussianBlur(30)))
    layer(img, lambda d: magic_circle(d, 512, 512, 390, (255, 220, 120, 255), 44), False)
    layer(img, lambda d: d.ellipse((432, 432, 592, 592), fill=WHITE), False)
    return img


def blur_paint():
    img = tile((255, 130, 160), (206, 56, 120))
    layer(img, lambda d: d.rounded_rectangle((130, 170, 894, 760), radius=50, fill=WHITE))

    def mosaic(d):
        colors = [(120, 190, 240), (170, 215, 245), (90, 150, 215), (200, 228, 248)]
        for y in range(3):
            for x in range(4):
                d.rectangle((200 + x * 96, 240 + y * 96, 296 + x * 96, 336 + y * 96), fill=colors[(x * 3 + y * 2 + x * y) % 4] + (255,))
    layer(img, mosaic, False)

    def brush(d):
        line(d, [(880, 260), (620, 640)], 92, (255, 196, 70, 255))
        line(d, [(640, 610), (590, 684)], 110, (150, 160, 180, 255))
        d.polygon([(500, 640), (640, 740), (560, 850), (400, 900), (440, 790)], fill=(236, 60, 90, 255))
        line(d, [(500, 680), (590, 745), (530, 830), (420, 880), (460, 790), (500, 680)], 40, (236, 60, 90, 255))
    layer(img, brush)
    return img


def login_history():
    img = tile((90, 170, 160), (24, 96, 110))

    def person(d):
        d.ellipse((300, 130, 580, 410), fill=WHITE)
        d.pieslice((150, 450, 730, 1130), 180, 360, fill=WHITE)
        d.rectangle((150, 780, 730, 800), fill=WHITE)
    layer(img, person)

    def clock(d):
        d.ellipse((520, 500, 920, 900), fill=(255, 206, 84, 255))
        d.ellipse((566, 546, 874, 854), fill=WHITE)
        line(d, [(720, 604), (720, 704), (796, 744)], 40, (44, 60, 84, 255))
    layer(img, clock)
    return img


ICONS = {
    "MoviePlayer": movie_player,
    "DuplicateFinder": duplicate_finder,
    "HeifToPng": heif_to_png,
    "Launcher": launcher,
    "LightLauncher": light_launcher,
    "LoginHistory": login_history,
    "Othello": othello,
    "StepCounter": step_counter,
    "ClaudeOffice": claude_office,
    "MagicLauncher": magic_launcher,
    "BlurPaint": blur_paint,
}

if __name__ == "__main__":
    run(ICONS)
