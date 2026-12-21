"""Rebuild Lyra's cooked surface materials via UE's PythonScript commandlet."""
import unreal as ue

edit = ue.MaterialEditingLibrary
assets = ue.AssetToolsHelpers.get_asset_tools()
folder = '/Game/Celestial'


def build(name, alloy=False, additive=False):
    dest = folder + '/' + name
    if ue.EditorAssetLibrary.does_asset_exist(dest):
        mat = ue.load_asset(dest)
        edit.delete_all_material_expressions(mat)
    else:
        mat = assets.create_asset(name, folder, ue.Material, ue.MaterialFactoryNew())
    mat.set_editor_property('two_sided', True)
    mat.set_editor_property('shading_model', ue.MaterialShadingModel.MSM_DEFAULT_LIT if alloy else ue.MaterialShadingModel.MSM_UNLIT)
    if additive:
        mat.set_editor_property('blend_mode', ue.BlendMode.BLEND_ADDITIVE)

    def node(kind, x, y, **props):
        expr = edit.create_material_expression(mat, getattr(ue, 'MaterialExpression' + kind), x, y)
        for key, val in props.items():
            expr.set_editor_property(key, val)
        return expr

    def link(a, b, pin):
        if not edit.connect_material_expressions(a, '', b, pin):
            raise RuntimeError('Cannot wire ' + pin)

    def output(expr, prop):
        if not edit.connect_material_property(expr, '', getattr(ue.MaterialProperty, 'MP_' + prop)):
            raise RuntimeError('Cannot wire ' + prop)

    # RGB = chromaticity / reflectance. UV0 = linear radiance and roughness.
    rgb = node('VertexColor', -800, -200)
    uv = node('TextureCoordinate', -900, 220)
    power = node('ComponentMask', -620, 220, r=True, g=False, b=False, a=False)
    link(uv, power, '')
    color = node('Multiply', -320, 100)
    link(rgb, color, 'A')
    link(power, color, 'B')
    output(color, 'EMISSIVE_COLOR')
    if alloy:
        rough = node('ComponentMask', -620, 450, r=False, g=True, b=False, a=False)
        link(uv, rough, '')
        output(rough, 'ROUGHNESS')
        output(rgb, 'BASE_COLOR')
        output(node('Constant', -360, -180, r=0.72), 'METALLIC')
    if additive:
        output(node('Constant', -360, -180, r=1.0), 'OPACITY')
    # The cook compiles shaders; this step also works under -nullrhi.
    if not ue.EditorAssetLibrary.save_loaded_asset(mat, False):
        raise RuntimeError('Save failed for ' + dest)
    ue.log('LYRA_MATERIAL_SAVED: ' + dest)


build('M_SiderealAlloy', alloy=True)
build('M_Radiance')
build('M_Aureole', additive=True)
