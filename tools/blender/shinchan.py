"""짱구의 볼과 머리선, 옷단을 단면으로 만들고 공용 스킨을 적용한다."""

import json
from math import cos, sin, tau
from pathlib import Path

import bpy

from generate_labpet_assets import (
    MODELS_ROOT, clear_scene, create_curve_tube, ensure_material, export_character,
    join_part_group, sample_surface_wpf, set_smooth_and_recalc, to_bl,
)


def surface(slot, rows, segments, point, close_base=True):
    vertices = [to_bl(*point(row, tau * i / segments))
                for row in rows for i in range(segments)]
    faces = []
    for start in range(0, len(vertices) - segments, segments):
        for i in range(segments):
            a = start + i
            b = start + (i + 1) % segments
            faces.append((a, b, b + segments, a + segments))
    if close_base:
        faces.append(tuple(reversed(range(segments))))
    faces.append(tuple(range(len(vertices) - segments, len(vertices))))
    mesh = bpy.data.meshes.new(slot)
    mesh.from_pydata(vertices, [], faces)
    obj = bpy.data.objects.new(slot, mesh)
    bpy.context.collection.objects.link(obj)
    mesh.materials.append(ensure_material(slot))
    set_smooth_and_recalc(obj)
    return obj


def outlined(obj, thickness=.016):
    shell = obj.copy()
    shell.data = obj.data.copy()
    bpy.context.collection.objects.link(shell)
    shell.data.materials.clear()
    # 일반 GLB 뷰어에서 외곽용 메시가 원본을 가리지 않도록 한다.
    material = ensure_material("outline")
    material.use_nodes = True
    material.node_tree.nodes.get("Principled BSDF").inputs["Alpha"].default_value = 0
    material.surface_render_method = "BLENDED"
    shell.data.materials.append(material)
    for vertex, original in zip(shell.data.vertices, obj.data.vertices):
        vertex.co += original.normal * thickness
    return [obj, shell]


def loft(slot, rows, segments=10):
    def point(row, angle):
        y, x, z, width, depth = row
        return x + width * sin(angle), y, z + depth * cos(angle)
    return surface(slot, rows, segments, point)


def oval(slot, x, y, z, width, height, depth, tilt=0, segments=10):
    def point(t, angle):
        u = width * cos(t) * sin(angle)
        v = height * sin(t)
        return (x + u * cos(tilt) - v * sin(tilt),
                y + u * sin(tilt) + v * cos(tilt), z + depth * cos(t) * cos(angle))
    return surface(slot, [i * 1.49 / 3 for i in range(-3, 4)], segments, point)


def build_shinchan():
    clear_scene()
    directory = Path(MODELS_ROOT) / "Characters" / "shinchan"
    for slot, color in {
        "peach": (1, .49, .30), "ink": (.009, .006, .009), "body": (.77, .038, .067),
        "nose_dark": (.13, .041, .033), "lemon": (1, .88, .105), "acc_gold": (1, .60, .04),
        "eye_highlight": (1, 1, 1), "acc_white": (1, 1, 1),
    }.items():
        ensure_material(slot).diffuse_color = (*color, 1)
    # 하단 볼을 왼쪽과 앞쪽으로 확장하고 이마까지 부드럽게 좁힌다.
    profile = [
        (.092, -.095, .088, .12, .15), (.107, -.086, .08, .335, .325),
        (.14, -.067, .057, .488, .43), (.19, -.064, .045, .57, .489),
        (.266, -.069, .037, .63, .518), (.356, -.073, .03, .657, .529),
        (.466, -.085, .024, .664, .531), (.543, -.077, .015, .638, .523),
        (.608, -.042, .008, .592, .514), (.641, .008, -.003, .536, .499),
        (.659, .049, -.01, .487, .481), (.743, .054, -.02, .425, .439),
        (.819, .054, -.022, .346, .366), (.873, .052, -.025, .261, .275),
        (.905, .05, -.025, .153, .159), (.916, .05, -.025, .04, .04),
    ]
    def skull(row, angle):
        y, x, z, width, radius = row
        # 볼의 돌출은 얼굴 앞쪽에 한정하고, 뒤통수는 좌우 대칭에 가깝게 만든다.
        cheek = max(0, .04 - x)
        lateral = sin(angle)
        cheek_weight = max(0, -.85 * lateral + .527 * cos(angle)) ** 5
        return (x + width * lateral + cheek * (1 - cheek_weight) * (1 - lateral) - .04,
                y + .036 * lateral * max(0, 1 - y / .55),
                z + radius * cos(angle) + .07 * cheek_weight + .133)

    head = surface("peach", profile, 32, skull)
    # 머리카락은 두피에서 살짝 띄우고 귀 앞에 짧은 구레나룻을 남긴다.
    def hair(level, a):
        edge = .37 + .538 * min(1, max(0, cos(a)) * 1.62) ** .6 - .135 * max(0, -cos(a))
        edge -= .043 * abs(sin(a)) ** 18
        # 위쪽 단면은 두피와 일치시켜 정수리에 피부가 비치지 않게 한다.
        y = max(edge + (level - .19) * .004, level)
        lower, upper = next((lo, hi) for lo, hi in zip(profile, profile[1:]) if hi[0] >= y)
        fraction = (y - lower[0]) / (upper[0] - lower[0])
        _, x, z, width, depth = [lo + (hi - lo) * fraction for lo, hi in zip(lower, upper)]
        return skull((y + .015, x, z, width + .031, depth + .031), a)

    details = [surface("ink", [row[0] for row in profile[3:]], 32, hair, close_base=False),
               *outlined(oval("peach", -.486, .303, -.055, .1, .14, .085, -.34)),
               *outlined(oval("peach", .543, .295, .22, .125, .157, .104, .38, 16))]

    def depth(x, y):
        return sample_surface_wpf(head, (x, y, 1.2))[1].z

    def stroke(slot, points):
        path = [(x, y, depth(x, y) + .014, r) for x, y, r in points]
        return create_curve_tube("Line", slot, path, resolution_u=3, bevel_resolution=0)

    def patch(slot, x, y, width, height, lift, tilt=0):
        def point(t, angle):
            u, v = width * t * cos(angle), height * t * sin(angle)
            px, py = x + u * cos(tilt) - v * sin(tilt), y + v * cos(tilt) + u * sin(tilt)
            return px, py, depth(px, py) + lift + .014 * (1 - t * t)
        return surface(slot, [.15, .78, 1], 20 if width > .08 else 12, point)

    expressions = []
    for side in (-1, 1):
        x = -.054 + side * .155
        details.append(stroke("ink", [(x + side * dx, y - .009 * side, r) for dx, y, r in [
            (-.119, .754, .011), (-.104, .761, .038), (-.043, .837, .05),
            (.007, .85, .054), (.055, .82, .052), (.113, .762, .045), (.13, .75, .012)]]))
        details.append(stroke("nose_dark", [(x + side * dx, y, r) for dx, y, r in [
            (-.133, .676, .004), (-.085, .741, .011), (.01, .761, .012),
            (.127, .714, .01), (.162, .636, .003)]]))

    for mood in ("Default", "Happy", "Sleepy", "Sparkle"):
        eyes = []
        for side in (-1, 1):
            x = -.054 + side * .155
            y = .598 - side * .014
            if mood in ("Default", "Sparkle"):
                eyes.extend([patch("ink", x, y, .125, .113, .015, -.09),
                             patch("eye_highlight", x - .009, y + .006, .032, .03, .038)])
                if mood == "Sparkle":
                    eyes.append(patch("eye_highlight", x + .054, y - .04, .019, .019, .038))
            else:
                bend = .064 if mood == "Happy" else -.04
                eyes.append(stroke("ink", [(x + .108 * u, y + bend * (1 - u*u), .018)
                                           for u in (-1, -.6, 0, .6, 1)]))
        expressions.append(join_part_group("Eyes_" + mood, eyes))
        if mood == "Happy":
            mouth = stroke("nose_dark", [(-.24, .252, .008), (-.16, .187, .015),
                                         (-.074, .19, .015), (.001, .255, .008)])
        else:
            mouth = patch("nose_dark", -.322, .20, .054, .039, .014, .67)
        expressions.append(join_part_group("Mouth_" + mood, [mouth]))

    parts = [join_part_group("Head", [*outlined(head, .017), *details]), *expressions]
    shirt = loft("body", [
        (-.405, 0, 0, .393, .298), (-.394, 0, 0, .451, .332),
        (-.361, 0, 0, .472, .35), (-.23, 0, 0, .469, .34),
        (-.06, 0, 0, .445, .317), (.067, 0, 0, .421, .286),
        (.089, 0, 0, .33, .182), (.126, 0, -.02, .22, .13)], 20)
    # 옷단과 반바지의 교차선은 얇은 박음질 띠로 마감한다.
    body = [shirt, loft("nose_dark", [
        (-.414, 0, 0, .394, .3), (-.402, 0, 0, .45, .333),
        (-.388, 0, 0, .444, .32)], 20)]
    for side, name in [(-1, "LeftArm"), (1, "RightArm")]:
        def mirrored(slot, rows):
            return loft(slot, [(y, side*x, z, w, d) for y, x, z, w, d in rows])

        sleeve = mirrored("body", [
            (-.238, .603, .111, .048, .055), (-.214, .6, .106, .066, .074),
            (-.14, .564, .088, .077, .086), (-.081, .531, .066, .085, .098),
            (-.031, .492, .04, .094, .11), (.032, .453, .016, .103, .123),
            (.096, .399, .0, .098, .11), (.121, .378, .0, .05, .064)])
        hand = oval("peach", side*.629, -.282, .126, .072, .079, .073)
        thumb = oval("peach", side*.578, -.278, .167, .036, .042, .039)
        parts.append(join_part_group(name, [*outlined(sleeve), *outlined(hand), thumb]))
        garments = [
            mirrored("lemon", [(-.601, .228, 0, .202, .201), (-.584, .225, 0, .235, .241),
                               (-.551, .225, 0, .245, .246), (-.43, .211, 0, .247, .25),
                               (-.385, .183, 0, .22, .204)]),
            mirrored("peach", [(-.746, .26, .03, .052, .054), (-.678, .26, .02, .068, .07),
                               (-.544, .25, .01, .084, .09)]),
            mirrored("acc_white", [(-.877, .26, .048, .043, .05), (-.73, .26, .03, .062, .068),
                                   (-.703, .26, .029, .068, .074), (-.692, .26, .029, .06, .066)]),
            mirrored("acc_gold", [(-.944, .328, .122, .146, .142), (-.932, .33, .124, .163, .157),
                                  (-.9, .323, .116, .155, .149), (-.859, .275, .064, .102, .104),
                                  (-.845, .26, .053, .069, .075)])]
        for garment in garments:
            body.extend(outlined(garment, .011))
    parts.append(join_part_group("Body", body))

    def xyz(x, y, z):
        return dict(x=x, y=y, z=z)

    meta = dict(coordinateSystem="WPF_Y_UP_Z_FRONT", unitScale=1, originOffset=xyz(0, 0, 0),
                headPivot=xyz(0, .094, 0), headSocket=xyz(.01, .93, .108), headRadiusX=.67,
                eyeBlinkCenter=xyz(-.054, .598, .64), auraSocket=xyz(0, 0, 0),
                leftArmPivot=xyz(-.397, .033, .022), rightArmPivot=xyz(.397, .033, .022),
                shadowY=-.95, shadowRadiusX=.56, shadowRadiusZ=.43,
                nameplateAnchor=xyz(0, -.95, .35))
    export_character(str(directory), parts, meta)
    (directory / "rig.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
