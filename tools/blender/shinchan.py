"""짱구의 얼굴 윤곽과 이목구비를 베지어 곡선으로 조형하고 공용 스킨을 적용한다."""

import json
from math import atan2, cos, exp, sin, tau
from pathlib import Path

import bmesh
import bpy

from generate_labpet_assets import (
    MODELS_ROOT, clear_scene, create_curve_tube, ensure_material, export_character,
    join_part_group, sample_surface_wpf, set_smooth_and_recalc, to_bl,
)


def surface(slot, rows, segments, point, close_base=True, poles=False):
    vertices = [to_bl(*point(row, tau * i / segments))
                for row in rows for i in range(segments)]
    faces = []
    for start in range(0, len(vertices) - segments, segments):
        for i in range(segments):
            a = start + i
            b = start + (i + 1) % segments
            faces.append((a, b, b + segments, a + segments))
    if poles:
        # 끝점에 모이는 단면은 작은 다각형 뚜껑 대신 한 꼭짓점을 공유한다.
        end = len(vertices)
        vertices.extend([to_bl(*point(-tau / 4, 0)), to_bl(*point(tau / 4, 0))])
        for i in range(segments):
            j = (i + 1) % segments
            faces.append((end, j, i))
            faces.append((end + 1, end - segments + i, end - segments + j))
    else:
        if close_base:
            faces.append(tuple(reversed(range(segments))))
        faces.append(tuple(range(len(vertices) - segments, len(vertices))))
    return geometry(slot, vertices, faces)


def geometry(slot, vertices, faces):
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
    return surface(slot, [i * tau / 12 for i in range(-2, 3)], segments, point, poles=True)


def contour(start, curves):
    """확대 이미지에서 잡은 접선과 끝점을 따라 베지어 윤곽을 샘플링한다."""
    points = []
    for handle1, handle2, end, count in curves:
        for i in range(count):
            t = i / count
            u = 1 - t
            points.append(tuple(u**3*a + 3*u*u*t*b + 3*u*t*t*c + t**3*d
                                for a, b, c, d in zip(start, handle1, handle2, end)))
        start = end
    return points


FACE_SLOPE = .065


def face_point(x, y, z):
    return ((x - 650) * .0011, .935 - (y - 78) * .00106 + FACE_SLOPE * z, z)


def sculpt_head():
    # 코의 오목한 지점에서 시작해 볼, 턱, 귀 뒤, 정수리 순으로 돈다.
    border = contour((264, 354), [
        ((245, 418), (121, 396), (63, 522), 7),
        ((0, 652), (20, 804), (143, 874), 8),
        ((323, 976), (773, 896), (1043, 809), 11),
        ((1140, 772), (1170, 569), (1102, 409), 6),
        ((1026, 211), (835, 73), (640, 80), 9),
        ((425, 74), (302, 193), (264, 354), 9),
    ])
    # 앞면은 볼의 비대칭을 보존하고 뒤로 갈수록 둥근 두개골에 수렴시킨다.
    def section(t, angle):
        x, y = border[round(angle * len(border) / tau) % len(border)]
        theta = atan2((y - 498) / 423, (x - 614) / 523)
        cheek = min(1, max(0, (305 - x) / 240))
        front = max(0, sin(t))
        back = max(0, -sin(t))
        radius = cos(t)
        # 측면 윤곽에서 앞뒤 단면의 접선이 이어지도록 뒤통수를 점진적으로 혼합한다.
        blend = back * back * (3 - 2 * back)
        px = x + blend * (643 + 485 * cos(theta) - x)
        py = y + blend * (499 + 420 * sin(theta) - y)
        px = px * radius + (1 - radius) * (632 - 24 * front)
        py = py * radius + (1 - radius) * (494 + 38 * front)
        # 외곽에서 중앙까지 하나의 타원 단면을 유지하고, 턱의 깊이는 안쪽으로 갈수록 줄인다.
        jaw = max(0, (y - 588) / 332)**2
        cheek = cheek * cheek * (3 - 2 * cheek)
        z = .078 + .503 * sin(t) + (.063 * cheek + .154 * jaw) * radius**3
        # 볼 아래쪽을 넓게 받쳐 이마와 턱 사이에 평평한 면이 남지 않게 한다.
        fullness = exp(-((px - 416) / 415)**2 - ((py - 813) / 202)**2)
        # 눈 주변은 외곽의 비대칭이 눈매까지 꺾지 않도록 타원체 중앙으로 부드럽게 연결한다.
        face = .576 - .00000107 * (px - 611)**2 - .00000092 * (py - 497)**2
        bridge = exp(-((px - 608) / 182)**2 - ((py - 454) / 211)**2)
        weight = 1 - (1 - front**2)**3
        z += weight * (face + .035 * bridge + .125 * fullness - z)
        return face_point(px, py, z)

    angles = [-1.38, -1.19, -.98, -.75, -.5, -.24, 0, .17, .35, .53, .68, .81, .94, 1.07, 1.21, 1.38]
    return surface("peach", angles, len(border), section, poles=True)


def hairline(head):
    # 머리선을 지나는 면을 직접 나눠 피부와 머리카락 사이에 틈이 생기지 않게 한다.
    def distance(co):
        x, z, y = co.x, -co.y, co.z
        brow = y - FACE_SLOPE*z - .916 + .099 * (x + .17) + .321 * (x + .17)**2
        # 귀 앞에서 관자놀이를 지나 이마로 이어지는 머리선을 한 곡면으로 자른다.
        temple = .089 + .39 * x + .26 * (y - .49) - z
        return min(y - .239 - .045 * x**2, max(brow, temple))

    bm = bmesh.new()
    bm.from_mesh(head.data)
    cuts = set()
    for edge in list(bm.edges):
        first, second = edge.verts
        a, b = distance(first.co), distance(second.co)
        if a * b < 0:
            _, cut = bmesh.utils.edge_split(edge, first, a / (a - b))
            cuts.add(cut)
    head.data.materials.append(ensure_material("ink"))
    for face in list(bm.faces):
        crossings = [v for v in face.verts if v in cuts]
        if len(crossings) == 2 and not bm.edges.get(tuple(crossings)):
            bmesh.utils.face_split(face, *crossings)
    for face in bm.faces:
        face.material_index = int(any(distance(v.co) > 0 for v in face.verts if v not in cuts))
    bm.to_mesh(head.data)
    bm.free()
    head.data.update()


def build_shinchan():
    clear_scene()
    directory = Path(MODELS_ROOT) / "Characters" / "shinchan"
    for slot, color in {
        "peach": (1, .54, .34), "ink": (.002, .001, .003), "body": (.77, .038, .067),
        "plum": (.22, .033, .06),
        "nose_dark": (.13, .041, .033), "lemon": (1, .88, .105), "acc_gold": (1, .60, .04),
        "eye_highlight": (1, 1, 1), "acc_white": (1, 1, 1),
    }.items():
        ensure_material(slot).diffuse_color = (*color, 1)
    head = sculpt_head()
    head_parts = outlined(head, .011)
    hairline(head)

    def ear(side):
        ear_edge = contour((1035, 624), [
            ((1085, 472), (1201, 487), (1248, 625), 7),
            ((1301, 794), (1234, 882), (1065, 815), 8),
            ((1005, 776), (1008, 694), (1035, 624), 5),
        ])
        offset = .315 if side < 0 else 0

        # 귀 바깥은 뒤로 기울이고 안쪽 뿌리는 볼 표면 아래까지 이으며 두 귀의 높이를 맞춘다.
        def section(t, angle):
            x, y = ear_edge[round(angle * len(ear_edge) / tau) % len(ear_edge)]
            u = (x - 1134) * cos(t)
            v = (y - 684) * cos(t)
            z = .169 - .00066 * u + .117 * sin(t) - .00009 * v
            if side < 0:
                return face_point(222 - .85 * u, 662 + .91 * v, z - offset)
            return face_point(1134 + u, 684 + v, z)

        obj = surface("peach", [-1.04, -.52, 0, .52, 1.04], len(ear_edge), section, poles=True)
        _, shell = outlined(obj, .009)
        # 볼과 귀가 겹치는 앞쪽에서는 외곽선이 안으로 파고들지 않도록 한다.
        for vertex, original in zip(shell.data.vertices, obj.data.vertices):
            blend = min(1, max(-.5, (.199 + original.co.y - offset) / .085))
            vertex.co = original.co.lerp(vertex.co, blend)
        return obj, shell

    details = [*ear(1), *ear(-1)]

    def depth(x, y):
        return sample_surface_wpf(head, (x, y, 1.2))[1].z

    def stroke(slot, points):
        path = [(x, y, depth(x, y) + .014, r) for x, y, r in points]
        return create_curve_tube("Line", slot, path, resolution_u=3, bevel_resolution=0)

    def patch(slot, x, y, width, height, lift, tilt=0):
        def point(t, angle):
            u, v = width * t * cos(angle), height * t * sin(angle)
            px, py = x + u * cos(tilt) - v * sin(tilt), y + v * cos(tilt) + u * sin(tilt)
            return px, py, depth(px, py) + lift + .004 * (1 - t * t)
        segments = 26 if width > .08 else 16
        rows = [1, .65, .3] if width > .08 else [1, .48]
        return surface(slot, rows, segments, point, close_base=False)

    def face_strip(slot, top, bottom, lift, divisions):
        # 양쪽 경계를 같은 간격으로 이마에 밀착시켜 회전 시 선이 뜨지 않게 한다.
        vertices, faces = [], []
        for i, (p, q) in enumerate(zip(top, bottom, strict=True)):
            for j in range(divisions + 1):
                origin = face_point(*(a + (b - a) * j / divisions for a, b in zip(p, q)), 1.2)
                hit, pos, _ = sample_surface_wpf(head, origin, (0, -FACE_SLOPE, -1))
                if not hit:
                    raise ValueError(f"얼굴 곡선이 머리 윤곽을 벗어났습니다. {slot} {origin}")
                vertices.append(to_bl(pos.x, pos.y, pos.z + lift))
                if i and j:
                    k = len(vertices) - 1
                    faces.append((k - divisions - 2, k - divisions - 1, k, k - 1))
        return geometry(slot, vertices, faces)

    expressions = []
    for side in (-1, 1):
        # 눈썹의 위아래 곡선을 분리해 안쪽 꼭짓점과 둥근 양 끝을 보존한다.
        upper = contour((332, 226), [
            ((320, 192), (406, 110), (452, 108), 9),
            ((490, 99), (570, 162), (578, 183), 8),
            ((590, 198), (580, 224), (567, 235), 4),
        ])
        lower = contour((333, 229), [
            ((353, 290), (408, 195), (454, 175), 9),
            ((475, 188), (519, 235), (534, 243), 8),
            ((547, 250), (560, 243), (567, 235), 4),
        ])
        if side < 0:
            upper = [(x + 10, y + 17) for x, y in upper]
            lower = [(x + 10, y + 17) for x, y in lower]
        else:
            upper = [(x + 349, y + 22 + .085*(x - 454)) for x, y in upper]
            lower = [(x + 349, y + 22 + .085*(x - 454)) for x, y in lower]
        details.append(face_strip("ink", upper, lower, .026, 4))
        arch = contour((307, 363), [((391, 233), (486, 241), (559, 366), 20)])
        if side > 0:
            arch = [(x * 1.14 + 304, y + 20 + .105*(x - 307)) for x, y in arch]
        details.append(face_strip("nose_dark", arch, [(x, y + 6) for x, y in arch], .008, 1))

    for mood in ("Default", "Happy", "Sleepy", "Sparkle"):
        eyes = []
        for side in (-1, 1):
            x = -.052 + side * .155
            y = .563 - side * .012
            if mood in ("Default", "Sparkle"):
                eyes.extend([patch("ink", x, y, .114, .095, .008, -.09),
                             patch("eye_highlight", x, y + .002, .041, .034, .014)])
                if mood == "Sparkle":
                    eyes.append(patch("eye_highlight", x + .054, y - .04, .019, .019, .015))
            else:
                bend = .064 if mood == "Happy" else -.04
                eyes.append(stroke("ink", [(x + .108 * u, y + bend * (1 - u*u), .018)
                                           for u in (-1, -.6, 0, .6, 1)]))
        expressions.append(join_part_group("Eyes_" + mood, eyes))
        if mood == "Happy":
            mouth = stroke("nose_dark", [(-.24, .252, .008), (-.16, .187, .015),
                                         (-.074, .19, .015), (.001, .255, .008)])
        else:
            # 옆에서 입이 턱 끝으로 처지거나 길게 찌그러지지 않도록 조정한다.
            mouth = patch("plum", -.322, .239, .089, .071, .009, 1.19)
        expressions.append(join_part_group("Mouth_" + mood, [mouth]))

    parts = [join_part_group("Head", [*head_parts, *details]), *expressions]
    shirt = loft("body", [
        (-.405, 0, 0, .393, .298), (-.394, 0, 0, .451, .332),
        (-.361, 0, 0, .472, .35), (-.23, 0, 0, .469, .34),
        (-.06, 0, 0, .445, .317), (.025, 0, 0, .421, .195),
        (.074, 0, 0, .33, .136), (.126, 0, -.02, .22, .13)], 20)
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
        thumb = oval("peach", side*.578, -.278, .167, .036, .042, .039, segments=8)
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
                headPivot=xyz(0, .094, 0), headSocket=xyz(-.028, .937, .108), headRadiusX=.67,
                eyeBlinkCenter=xyz(-.052, .563, .61), auraSocket=xyz(0, 0, 0),
                leftArmPivot=xyz(-.397, .033, .022), rightArmPivot=xyz(.397, .033, .022),
                shadowY=-.95, shadowRadiusX=.56, shadowRadiusZ=.43,
                nameplateAnchor=xyz(0, -.95, .35))
    export_character(str(directory), parts, meta)
    (directory / "rig.json").write_text(json.dumps(meta, indent=2) + "\n", encoding="utf-8")
