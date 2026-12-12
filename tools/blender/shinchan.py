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


def loft(slot, rows, segments=16):
    def point(row, angle):
        y, x, z, width, depth = row
        return x + width * sin(angle), y, z + depth * cos(angle)
    return surface(slot, rows, segments, point)


def oval(slot, x, y, z, width, height, depth, tilt=0):
    def point(t, angle):
        u = width * cos(t) * sin(angle)
        v = height * sin(t)
        return (x + u * cos(tilt) - v * sin(tilt),
                y + u * sin(tilt) + v * cos(tilt), z + depth * cos(t) * cos(angle))
    return surface(slot, [i * 1.51 / 4 for i in range(-4, 5)], 12, point)


def build_shinchan():
    clear_scene()
    directory = Path(MODELS_ROOT) / "Characters" / "shinchan"
    # 하단 볼을 왼쪽과 앞쪽으로 확장하고 이마까지 부드럽게 좁힌다.
    profile = [
        (.065, -.06, .04, .10, .13), (.077, -.06, .04, .31, .32),
        (.107, -.07, .05, .46, .43), (.16, -.08, .06, .565, .505),
        (.235, -.09, .063, .628, .548), (.325, -.094, .063, .653, .56),
        (.415, -.088, .054, .646, .558), (.49, -.063, .038, .614, .542),
        (.54, -.027, .018, .57, .52), (.59, .018, .0, .524, .49),
        (.67, .035, -.018, .482, .45), (.746, .044, -.022, .423, .405),
        (.811, .05, -.025, .343, .335), (.865, .05, -.025, .25, .25),
        (.897, .05, -.025, .143, .15), (.91, .05, -.025, .04, .04),
    ]
    head = loft("peach", profile, 48)
    # 머리카락은 두피에서 살짝 띄우고 귀 앞에 짧은 구레나룻을 남긴다.
    def hair(t, a):
        edge = .38 + .512 * max(0, cos(a)) ** .28 - .135 * max(0, -cos(a))
        edge -= .058 * abs(sin(a)) ** 18
        y = edge * (1 - t) + profile[-1][0] * t
        lower, upper = next((lo, hi) for lo, hi in zip(profile, profile[1:]) if hi[0] >= y)
        fraction = (y - lower[0]) / (upper[0] - lower[0])
        _, x, z, width, depth = [lo + (hi - lo) * fraction for lo, hi in zip(lower, upper)]
        return x + (width + .018) * sin(a), y + .014 * t, z + (depth + .018) * cos(a)

    details = [surface("ink", [i / 13 for i in range(14)], 48, hair, close_base=False),
               oval("peach", -.645, .303, -.141, .098, .14, .085, -.34),
               oval("peach", .555, .285, .08, .135, .167, .104, .36)]

    def depth(x, y):
        return sample_surface_wpf(head, (x, y, 1.2))[1].z

    def stroke(slot, points):
        path = [(x, y, depth(x, y) + .007, r) for x, y, r in points]
        return create_curve_tube("Line", slot, path, resolution_u=3, bevel_resolution=1)

    def patch(slot, x, y, width, height, lift, tilt=0):
        def point(t, angle):
            u, v = width * t * cos(angle), height * t * sin(angle)
            px, py = x + u * cos(tilt) - v * sin(tilt), y + v * cos(tilt) + u * sin(tilt)
            return px, py, depth(px, py) + lift + .014 * (1 - t * t)
        return surface(slot, [.035, .38, .72, .94, 1], 20, point)

    expressions = []
    for side in (-1, 1):
        x = -.052 + side * .163
        details.append(stroke("ink", [(x + side * dx, y, r) for dx, y, r in [
            (-.103, .718, .012), (-.076, .755, .038), (-.012, .806, .05),
            (.04, .809, .049), (.109, .748, .042), (.144, .696, .012)]]))
        details.append(stroke("nose_dark", [(x + side * dx, y, r) for dx, y, r in [
            (-.13, .629, .003), (-.076, .701, .009), (.029, .712, .01),
            (.127, .648, .009), (.162, .58, .003)]]))

    for mood in ("Default", "Happy", "Sleepy", "Sparkle"):
        eyes = []
        for side in (-1, 1):
            x = -.052 + side * .163
            if mood in ("Default", "Sparkle"):
                eyes.extend([patch("ink", x, .538, .126, .117, .011),
                             patch("eye_highlight", x - .009, .546, .034, .032, .03)])
                if mood == "Sparkle":
                    eyes.append(patch("eye_highlight", x + .054, .498, .019, .019, .03))
            else:
                bend = .064 if mood == "Happy" else -.04
                eyes.append(stroke("ink", [(x + .108 * u, .53 + bend * (1 - u*u), .018)
                                           for u in (-1, -.6, 0, .6, 1)]))
        expressions.append(join_part_group("Eyes_" + mood, eyes))
        if mood == "Happy":
            mouth = stroke("nose_dark", [(-.24, .252, .008), (-.16, .187, .015),
                                         (-.074, .19, .015), (.001, .255, .008)])
        else:
            mouth = patch("nose_dark", -.315, .218, .061, .042, .012, .67)
        expressions.append(join_part_group("Mouth_" + mood, [mouth]))

    parts = [join_part_group("Head", [head, *details]), *expressions]
    body = [loft("body", [
        (-.405, 0, 0, .32, .24), (-.394, 0, 0, .442, .32),
        (-.361, 0, 0, .472, .341), (-.23, 0, 0, .469, .34),
        (-.06, 0, 0, .445, .317), (.067, 0, 0, .421, .286),
        (.132, 0, 0, .35, .24), (.16, 0, 0, .24, .2)], 32)]
    for side, name in [(-1, "LeftArm"), (1, "RightArm")]:
        def mirrored(slot, rows):
            return loft(slot, [(y, side*x, z, w, d) for y, x, z, w, d in rows])

        sleeve = mirrored("body", [
            (-.199, .582, .111, .041, .047), (-.181, .577, .106, .069, .074),
            (-.07, .519, .061, .086, .098), (.032, .453, .016, .103, .123),
            (.096, .399, .0, .098, .11), (.121, .378, .0, .05, .064)])
        hand = oval("peach", side*.606, -.235, .126, .073, .079, .073)
        thumb = oval("peach", side*.554, -.236, .167, .035, .04, .039)
        parts.append(join_part_group(name, [sleeve, hand, thumb]))
        body.extend([
            mirrored("lemon", [(-.601, .232, 0, .192, .232), (-.584, .23, 0, .235, .278),
                               (-.551, .23, 0, .245, .283), (-.42, .213, 0, .253, .31),
                               (-.34, .202, 0, .235, .272)]),
            mirrored("peach", [(-.746, .26, .03, .052, .054), (-.678, .26, .02, .068, .07),
                               (-.544, .25, .01, .084, .09)]),
            mirrored("acc_white", [(-.877, .26, .048, .043, .05), (-.73, .26, .03, .062, .068),
                                   (-.703, .26, .029, .068, .074), (-.692, .26, .029, .06, .066)]),
            mirrored("acc_gold", [(-.944, .328, .122, .146, .142), (-.932, .33, .124, .163, .157),
                                  (-.9, .323, .116, .155, .149), (-.859, .275, .064, .102, .104),
                                  (-.845, .26, .053, .069, .075)])])
    parts.append(join_part_group("Body", body))

    def xyz(x, y, z):
        return dict(x=x, y=y, z=z)

    meta = dict(coordinateSystem="WPF_Y_UP_Z_FRONT", unitScale=1, originOffset=xyz(0, 0, 0),
                headPivot=xyz(0, .094, 0), headSocket=xyz(.035, .925, -.027), headRadiusX=.67,
                eyeBlinkCenter=xyz(-.052, .538, .51), auraSocket=xyz(0, 0, 0),
                leftArmPivot=xyz(-.397, .033, .022), rightArmPivot=xyz(.397, .033, .022),
                shadowY=-.95, shadowRadiusX=.56, shadowRadiusZ=.43,
                nameplateAnchor=xyz(0, -.95, .35))
    export_character(str(directory), parts, meta)
    (directory / "rig.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
