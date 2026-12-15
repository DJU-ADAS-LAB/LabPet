"""꿈돌이의 둥근 머리, 별 안테나와 짧은 팔다리를 공용 리그에 맞춰 생성한다."""

import json
from math import cos, sin, tau
from pathlib import Path

import bpy

from generate_labpet_assets import (
    MODELS_ROOT, clear_scene, create_curve_tube, create_sculpted_quad_mesh,
    ensure_material, export_character, join_part_group, sample_surface_wpf,
    set_smooth_and_recalc, to_bl,
)


def rings(slot, sections, count, position, close_end=True):
    vertices = [to_bl(*position(row, i, tau * i / count)) for row in sections for i in range(count)]
    faces = [tuple(reversed(range(count)))]
    for start in range(0, len(vertices) - count, count):
        for i in range(count):
            a, b = start + i, start + (i + 1) % count
            faces.append((a, b, b + count, a + count))
    if close_end:
        faces.append(tuple(range(len(vertices) - count, len(vertices))))
    mesh = bpy.data.meshes.new(slot)
    mesh.from_pydata(vertices, [], faces)
    obj = bpy.data.objects.new(slot, mesh)
    bpy.context.collection.objects.link(obj)
    mesh.materials.append(ensure_material(slot))
    set_smooth_and_recalc(obj)
    return obj


def loft(rows, count=20):
    def point(row, _, angle):
        y, x, z, rx, rz = row
        return x + rx * sin(angle), y, z + rz * cos(angle)
    return rings("body", rows, count, point)


def star():
    # 꼭짓점과 골마다 이차 곡선을 넣어 뾰족한 모서리를 둥글게 깎는다.
    corners = []
    for i in range(10):
        angle = tau * (i / 10 + .121)
        r = .187 if i % 2 == 0 else .109
        corners.append((r * cos(angle), r * sin(angle)))
    border = []
    for i, p in enumerate(corners):
        a, b = corners[i - 1], corners[(i + 1) % 10]
        cut = .39 if i % 2 == 0 else .26
        for t in (0, .25, .5, .75, 1):
            border.append(tuple(y + cut * ((1-t)**2 * (x-y) + t*t * (z-y))
                                for x, y, z in zip(a, p, b)))

    def point(row, i, _):
        scale, depth = row
        u, v = border[i]
        return -.438 + scale*u, .813 + scale*v, .071 + depth
    return rings("star_blue", [(.28, -.069), (.75, -.054), (.94, -.032), (1, 0),
                               (.94, .032), (.75, .054), (.28, .069)], len(border), point)


def build_kkumdori():
    clear_scene()
    for slot, rgb in {"body": (1, .624, .223), "star_blue": (.147, .347, .708),
                      "blush": (.95, .36, .125), "ink": (.023, .011, .012),
                      "eye_highlight": (1, 1, 1)}.items():
        ensure_material(slot).diffuse_color = (*rgb, 1)

    # 뺨에서 폭이 가장 넓고 턱 밑은 완만하게 평평한 단면이다.
    head = loft([(y, 0, z, w, d) for y, z, w, d in [
        (-.309, .04, .09, .10), (-.305, .04, .204, .20), (-.29, .04, .381, .348),
        (-.26, .035, .513, .427), (-.208, .025, .612, .491), (-.14, .014, .67, .526),
        (-.055, 0, .693, .547), (.04, 0, .691, .552), (.139, 0, .675, .548),
        (.24, 0, .643, .53), (.34, 0, .595, .496), (.43, 0, .534, .448),
        (.51, 0, .462, .394), (.578, 0, .381, .334), (.635, 0, .29, .26),
        (.677, 0, .195, .174), (.701, 0, .103, .09), (.709, 0, .033, .03)]], 40)

    def depth(x, y):
        hit, pos, _ = sample_surface_wpf(head, (x, y, 1.2))
        if not hit:
            raise ValueError(f"꿈돌이 얼굴 범위 밖입니다. {x}, {y}")
        return pos.z

    def blush(side):
        cx, cy = side * .356, .031
        def point(r, _, angle):
            x, y = cx + .229*r*cos(angle), cy + .179*r*sin(angle)
            return x, y, depth(x, y) + .009
        patch = rings("blush", [.12, .34, .56, .77, 1], 24, point, close_end=False)
        # 양쪽 볼에 같은 방사형 색을 쓰도록 각각의 중심을 UV 중앙에 맞춘다.
        mesh = patch.data
        uv = mesh.uv_layers.new()
        for loop in mesh.loops:
            p = mesh.vertices[loop.vertex_index].co
            uv.data[loop.index].uv = (.5 + (p.x - cx) / .458, .5 + (p.z - cy) / .358)
        return patch

    antenna = create_curve_tube("Antenna", "ink", [
        (-.016, .654, 0, .009), (.036, .826, .01, .008), (-.069, 1.037, .022, .007),
        (-.215, .979, .043, .007), (-.375, .891, .065, .008)], 6, 1)
    details = [head, antenna, star()]
    body = [loft([(y, 0, 0, w, d) for y, w, d in [
        (-.786, .11, .098), (-.764, .196, .172), (-.708, .265, .23), (-.633, .305, .27),
        (-.539, .317, .285), (-.449, .304, .268), (-.36, .268, .238),
        (-.283, .205, .188), (-.224, .116, .107)]], 28)]
    parts = []
    for side, name in ((-1, "LeftArm"), (1, "RightArm")):
        def mirrored(rows):
            return loft([(y, side*x, z, w, d) for y, x, z, w, d in rows])

        details.append(mirrored([
            (.046, .571, -.053, .04, .047), (.105, .607, -.053, .091, .101),
            (.19, .651, -.05, .119, .12), (.281, .692, -.047, .112, .105),
            (.361, .733, -.04, .076, .075), (.412, .76, -.035, .043, .043),
            (.424, .763, -.035, .016, .016)]))
        details.append(blush(side))
        arm = mirrored([
            (-.676, .432, .129, .02, .021), (-.67, .434, .128, .047, .048),
            (-.655, .435, .126, .073, .075), (-.631, .436, .12, .095, .098),
            (-.60, .433, .111, .11, .112), (-.568, .426, .10, .116, .118),
            (-.491, .387, .103, .121, .12), (-.42, .331, .092, .132, .123),
            (-.361, .279, .084, .125, .116), (-.317, .214, .078, .093, .095),
            (-.294, .177, .09, .057, .06)])
        parts.append(join_part_group(name, [arm]))
        body.append(mirrored([
            (-.966, .235, .12, .163, .173), (-.958, .235, .12, .214, .231),
            (-.936, .237, .112, .226, .249), (-.905, .229, .105, .218, .244),
            (-.862, .21, .086, .199, .211), (-.817, .178, .056, .166, .162),
            (-.775, .15, .023, .121, .118), (-.71, .139, 0, .082, .084)]))

    eye_y = .14
    for mood in ("Default", "Happy", "Sleepy", "Sparkle"):
        eyes = []
        for side in (-1, 1):
            x = .112 * side
            if mood in ("Happy", "Sleepy"):
                bend = .036 if mood == "Happy" else -.018
                path = []
                for u in (-1, -.66, -.33, 0, .33, .66, 1):
                    px, py = x + .059*u, eye_y + bend * (1-u*u)
                    path.append((px, py, depth(px, py) + .011, .014 - .008*u*u))
                eyes.append(create_curve_tube("Lid", "ink", path, 3, 1))
                continue
            center = depth(x, eye_y)
            def eye_shape(u, v, w, nx, ny, nz):
                u *= 1 + .33*ny*ny
                return u, v, w + depth(x+u, eye_y+v) - center
            eyes.append(create_sculpted_quad_mesh("Eye", "ink", (x, eye_y, center),
                        (.035, .105, .028), sculpt_fn=eye_shape))
            for dx, dy, r in ([(-.006, .062, .016), (.011, -.028, .009)]
                              if mood == "Sparkle" else [(-.005, .069, .011)]):
                eyes.append(create_sculpted_quad_mesh("Light", "eye_highlight",
                    (x+dx, eye_y+dy, depth(x+dx, eye_y+dy)+.022), (r, r, .007), subsurf_levels=1))
        parts.append(join_part_group("Eyes_" + mood, eyes))

    parts.extend([join_part_group("Head", details), join_part_group("Body", body)])

    def xyz(x, y, z):
        return dict(x=x, y=y, z=z)

    meta = dict(coordinateSystem="WPF_Y_UP_Z_FRONT", unitScale=1, originOffset=xyz(0, 0, 0),
                headPivot=xyz(0, -.253, 0), headSocket=xyz(0, .71, 0), headRadiusX=.69,
                eyeBlinkCenter=xyz(0, eye_y, .55), auraSocket=xyz(0, 0, 0),
                leftArmPivot=xyz(-.27, -.326, .19), rightArmPivot=xyz(.27, -.326, .19),
                shadowY=-.971, shadowRadiusX=.54, shadowRadiusZ=.36,
                nameplateAnchor=xyz(0, -.971, .33))
    directory = Path(MODELS_ROOT) / "Characters" / "kkumdori"
    export_character(str(directory), parts, meta)
    (directory / "rig.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
