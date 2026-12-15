"""두 버전의 WPF 출력 PNG를 같은 축척의 비교표와 동작 미리보기로 묶는다."""

import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

before, after, sequence, output = map(Path, sys.argv[1:])
output.mkdir(parents=True, exist_ok=True)
species = [
    ("mochi_spirit", "말랑 모찌 정령"), ("chibi_cat", "치비 고양이"), ("fluffy_cloud", "솜구름"),
    ("fluffy_puppy", "솜뭉치 강아지"), ("hachiware", "하치와레"), ("chiikawa", "치이카와"), ("usagi", "우사기"),
]
poses = ["정면", "측면", "후면", "사선", "인사", "수면", "타이핑", "춤1", "춤2"]
paper = "#f2ede7"
ink = "#413b44"
font = ImageFont.truetype("C:/Windows/Fonts/malgun.ttf", 19)
overview = Image.new("RGB", (168 * 7, 422), paper)
summary = ImageDraw.Draw(overview)
for column, (key, name) in enumerate(species):
    sheet = Image.new("RGB", (138 + 320 * len(poses), 1140), paper)
    draw = ImageDraw.Draw(sheet)
    summary.text((column * 168 + 13, 8), name, font=font, fill=ink)
    draw.text((8, 8), name, font=font, fill=ink)
    for index, pose in enumerate(poses):
        x = 138 + 320 * index
        draw.text((x + 112, 8), {"사선": "45도", "춤1": "춤 · 1", "춤2": "춤 · 2"}.get(pose, pose), font=font, fill=ink)
        for row, (folder, y, label) in enumerate([
            (before, 38, "v0.3.5"), (after, 358, "스켈레톤"),
            (before / "기본크기", 678, "v0.3.5"), (after / "기본크기", 902, "스켈레톤"),
        ]):
            with Image.open(folder / f"{key}_{pose}.png") as im:
                im = im.convert("RGBA")
            sheet.paste(im, (x + (320-im.width)//2, y), im)
            if index == 0:
                draw.text((10, y + 70), label, font=font, fill=ink)
                draw.text((10, y + 95), f"{im.width} × {im.height}", font=font, fill=ink)
            if index == 3 and row < 2:
                mini = im.resize((168, 168), Image.Resampling.LANCZOS)
                overview.paste(mini, (column * 168, 32 + row*185), mini)
    sheet.save(output / (name.replace(" ", "_") + ".png"), optimize=True)
summary.text((10, 391), "위  v0.3.5       아래  스켈레톤 적용", font=font, fill=ink)
overview.save(output / "외형_비교.png", optimize=True)

frames = []
for filename in sorted(sequence.glob("*.png")):
    with Image.open(filename) as image:
        frame = Image.new("RGB", image.size, paper)
        frame.paste(image, mask=image.getchannel("A"))
        frames.append(frame)
frames[0].save(output / "우사기_동작.gif", save_all=True, append_images=frames[1:], duration=50, loop=0)
