"""A feature module that is not part of the player: the tests load it from this folder.

Stands in for a computer's graphics cards, so that the tests of the device cascade run on a
computer without any. Its section names the backends that list a card ("listed", such as
["OPTIX", "CUDA"]) and those whose render then fails ("fails"), as OptiX fails when the driver's
OptiX library does not suit Blender's kernels: the render stops at its start, Blender calls it
cancelled, leaves the frame it was at as an empty file and raises the error below. A render on a
backend that does not fail is Blender's own, on the CPU.

It must come first in the plan's "features": it replaces how the player finds a card (api.enable_gpu)
before the "look" module runs, and how the "output" module renders.
"""

import os

import bpy

from thide_player import api
from thide_player.modules import output

SECTION = "gpu_double"

# What Blender 5.0 raises when it cannot compile its OptiX kernels.
ERROR = ("Error: Unable to compile OptiX kernels at runtime. Set OPTIX_ROOT_DIR environment variable "
         "to a directory containing the OptiX SDK.")


def build(ctx, section):
    listed = set(section.get("listed", []))
    fails = set(section.get("fails", []))
    render_scene = output.render_scene

    def enable_gpu(backend):
        api.report("gpu-double-listed", "%s=%d" % (backend, backend in listed))
        return backend in listed

    def failing_render_scene(still):
        scene = bpy.context.scene
        backend = scene.get(api.GPU_KEY)
        if scene.cycles.device != "GPU" or backend not in fails:
            # Cycles renders on the CPU when no card is in use.
            render_scene(still)
            return
        api.report("gpu-double-failed", backend)
        if not still and "#" in scene.render.filepath:
            first = bpy.path.abspath(scene.render.frame_path(frame=scene.frame_start))
            os.makedirs(os.path.dirname(first), exist_ok=True)
            open(first, "wb").close()
        for handler in list(bpy.app.handlers.render_cancel):
            handler(scene)
        raise RuntimeError(ERROR)

    api.enable_gpu = enable_gpu
    output.render_scene = failing_render_scene
