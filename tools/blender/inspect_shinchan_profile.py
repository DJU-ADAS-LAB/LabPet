"""Inspect head silhouettes and surface continuity without changing exported assets."""
import sys
from pathlib import Path
from math import radians, sin, cos

sys.path.insert(0, str(Path(__file__).resolve().parent))
import bpy
import shinchan
from generate_labpet_assets import clear_scene, to_bl, to_wpf

clear_scene()
head = shinchan.sculpt_head()
head.data.update()


def inspect_features():
    # 기존 에셋을 덮어쓰지 않고 얼굴 전체의 측면 투영을 비교한다.
    from tempfile import TemporaryDirectory
    with TemporaryDirectory() as temp:
        shinchan.MODELS_ROOT = temp
        folder = Path(temp) / 'Characters' / 'shinchan'
        folder.mkdir(parents=True, exist_ok=True)
        shinchan.export_character = lambda *args: None
        shinchan.build_shinchan()
        bpy.context.view_layer.update()
        objects = [obj for obj in bpy.context.scene.objects
                   if obj.type == 'MESH' and obj.name in ('Head', 'Eyes_Default', 'Mouth_Default')]
        print('Face objects:', [obj.name for obj in objects])
        symbols = {'peach': '.', 'ink': '#', 'eye_highlight': 'O', 'plum': 'M', 'nose_dark': '+'}
        for angle in (-90, -65, -40, 0):
            a = radians(angle)
            direction = to_bl(-sin(a), 0, -cos(a))
            print(f'FEATURES {angle}')
            for row in range(38):
                y = .96 - row * .025
                line = []
                for col in range(81):
                    u = (col - 40) * .019
                    origin = to_bl(u*cos(a) + 2*sin(a), y, -u*sin(a) + 2*cos(a))
                    nearest, symbol = 10, ' '
                    for obj in objects:
                        inv = obj.matrix_world.inverted()
                        local = inv @ origin
                        ray = inv.to_3x3() @ direction
                        for _ in range(6):
                            hit, point, normal, index = obj.ray_cast(local, ray)
                            if not hit:
                                break
                            slot = obj.data.polygons[index].material_index
                            material = obj.material_slots[slot].material.name
                            if material == 'outline':
                                local = point + ray * .0001
                                continue
                            distance = (obj.matrix_world @ point - origin).length
                            if distance < nearest:
                                nearest, symbol = distance, symbols.get(material, '?')
                                if obj.name == 'Eyes_Default' and material == 'ink':
                                    symbol = 'R' if (obj.matrix_world @ point).x > -.052 else 'L'
                            break
                    line.append(symbol)
                print(''.join(line))


def inspect(angle):
    a = radians(angle)
    direction = to_bl(-sin(a), 0, -cos(a))
    print(f'\nVIEW {angle} degrees')
    for row in range(39):
        y = .96 - row * .025
        line = []
        depths = []
        for col in range(81):
            u = (col - 40) * .019
            origin = to_bl(u*cos(a) + 2*sin(a), y, -u*sin(a) + 2*cos(a))
            hit, point, normal, _ = head.ray_cast(origin, direction)
            if not hit:
                line.append(' ')
                continue
            shade = max(0, min(1, -normal.dot(direction)))
            line.append(' .:-=+*#%@'[round(shade * 9)])
            depths.append(u)
        bounds = f'{min(depths):+.3f} {max(depths):+.3f}' if depths else ''
        print(f'{y:.3f} |{"".join(line)}| {bounds}')


for angle in (-90, -55, 0, 55, 90):
    inspect(angle)

print('\nHorizontal sections: y, front depth at x=-.60 through +.50')
for row in range(17):
    y = .88 - row * .05
    values = []
    for i in range(-12, 11):
        hit, point, _, _ = head.ray_cast(to_bl(i*.05, y, 1.5), to_bl(0, 0, -1))
        values.append(f'{to_wpf(point).z:.3f}' if hit else '  -  ')
    print(f'{y:.2f}: ' + ' '.join(values))

inspect_features()
