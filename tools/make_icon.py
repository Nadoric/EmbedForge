"""生成 EmbedForge 图标：青色渐变圆角方块 + 芯片 + 闪电。用法：python tools/make_icon.py"""
from PIL import Image, ImageDraw
import os

S = 1024
OUT = os.path.join(os.path.dirname(__file__), "..", "src", "EmbedForge", "Assets")


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def make():
    # 背景渐变
    grad = Image.new("RGB", (S, S))
    px = grad.load()
    c1, c2 = (16, 185, 160), (37, 99, 235)
    for y in range(S):
        for x in range(S):
            t = (x * 0.45 + y * 0.55) / S
            px[x, y] = lerp(c1, c2, min(1, max(0, t)))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([40, 40, S - 40, S - 40], radius=220, fill=255)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)

    # 芯片引脚
    body = (262, 262, S - 262, S - 262)
    pin_w, pin_l, n = 44, 92, 4
    span = body[2] - body[0]
    for i in range(n):
        c = body[0] + span * (i + 0.5) / n
        d.rounded_rectangle([c - pin_w / 2, body[1] - pin_l, c + pin_w / 2, body[1] + 10], radius=14, fill=(236, 253, 248))
        d.rounded_rectangle([c - pin_w / 2, body[3] - 10, c + pin_w / 2, body[3] + pin_l], radius=14, fill=(236, 253, 248))
        d.rounded_rectangle([body[0] - pin_l, c - pin_w / 2, body[0] + 10, c + pin_w / 2], radius=14, fill=(236, 253, 248))
        d.rounded_rectangle([body[2] - 10, c - pin_w / 2, body[2] + pin_l, c + pin_w / 2], radius=14, fill=(236, 253, 248))
    # 芯片本体
    d.rounded_rectangle(body, radius=70, fill=(17, 24, 39))
    d.rounded_rectangle([body[0] + 26, body[1] + 26, body[2] - 26, body[3] - 26], radius=50, outline=(45, 212, 180), width=10)
    d.ellipse([body[0] + 56, body[1] + 56, body[0] + 96, body[1] + 96], fill=(45, 212, 180))
    # 闪电
    cx, cy = S / 2, S / 2
    bolt = [(cx + 40, cy - 190), (cx - 100, cy + 30), (cx - 5, cy + 30), (cx - 45, cy + 190), (cx + 105, cy - 40), (cx + 8, cy - 40)]
    d.polygon(bolt, fill=(250, 204, 21))
    return img


def main():
    os.makedirs(OUT, exist_ok=True)
    img = make()
    img.resize((256, 256), Image.LANCZOS).save(os.path.join(OUT, "app.png"))
    img.save(os.path.join(OUT, "app.ico"), sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    print("图标已生成：", os.path.abspath(OUT))


if __name__ == "__main__":
    main()
