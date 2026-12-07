"""Inspect a game-produced capture; optional assertions for the isolated Create fixture."""
import argparse, hashlib, json, struct, zipfile, array, math, sys
p=argparse.ArgumentParser();p.add_argument('path');p.add_argument('--create-fixture',action='store_true');p.add_argument('--vanilla-fixture',action='store_true');p.add_argument('--expected-frames',type=int,default=60);a=p.parse_args()
with zipfile.ZipFile(a.path) as z:
    assert z.testzip() is None
    manifest=json.loads(z.read('manifest.json'));data=z.read('scene.glb')
assert struct.unpack_from('<III',data)==(0x46546c67,2,len(data))
length=struct.unpack_from('<I',data,12)[0];scene=json.loads(data[20:20+length]);binary=data[28+length:]
for key in ('buffers','images'):
    assert all('uri' not in entry for entry in scene.get(key,[]))
assert all(len(mesh['primitives'])<=240 for mesh in scene['meshes'])
for view in scene['bufferViews']:
    assert view.get('byteOffset',0)+view['byteLength']<=len(binary)
# Check streamed accessor boundaries and values, including partial final buffers.
for accessor in scene['accessors']:
    view=scene['bufferViews'][accessor['bufferView']]
    width={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4}[accessor['type']]
    size=accessor['count']*width*4
    offset=accessor.get('byteOffset',0)
    assert offset+size<=view['byteLength']
    start=view.get('byteOffset',0)+offset
    if accessor['componentType']==5126:
        values=array.array('f');values.frombytes(binary[start:start+size])
        if sys.byteorder!='little':values.byteswap()
        assert all(math.isfinite(value) for value in values)
        if 'min' in accessor:
            for component in range(width):
                assert math.isclose(min(values[component::width]),accessor['min'][component],rel_tol=1e-6,abs_tol=1e-6)
                assert math.isclose(max(values[component::width]),accessor['max'][component],rel_tol=1e-6,abs_tol=1e-6)
frames=manifest.get('frameCount',1)
if frames>1:
    assert len(scene['animations'])==1
    assert len(scene['animations'][0]['channels'])==frames
if a.create_fixture:
    assert manifest['source']['mods']['create']=='6.0.8'
    emitted=manifest['vertexContributions']
    for name in ('block_entity:minecraft:chest','block_entity:minecraft:bed','block_entity:minecraft:banner','block_entity:minecraft:sign','block_entity:minecraft:skull','block_entity:create:simple_kinetic','block_entity:create:mechanical_mixer','block_entity:create:motor','entity:minecraft:cow','entity:minecraft:villager','fluid:minecraft:water','fluid:minecraft:lava'):
        assert emitted.get(name,0)>0, f'No captured geometry for {name}'
    assert not any('failed' in w.lower() or 'unsupported primitive' in w.lower() or 'texture state not captured' in w.lower() for w in manifest['coverage']['warnings'])
if a.vanilla_fixture:
    assert manifest['source']['minecraftVersion']=='1.21.8'
    assert 'create' not in manifest['source']['mods']
    assert frames==a.expected_frames and abs(manifest['requestedFps']-60)<0.01
    times=manifest['sampleTimesSeconds'];assert len(times)==frames and times[0]==0 and all(x<y for x,y in zip(times,times[1:]))
    assert abs(manifest['actualSamplesPerSecond']-(frames-1)/times[-1])<0.01
    sampler=scene['animations'][0]['samplers'][0];accessor=scene['accessors'][sampler['input']]
    assert abs(accessor['max'][0]-times[-1]-manifest['frameIntervalSeconds'])<0.001
    for name in ('block_entity:minecraft:chest','block_entity:minecraft:bed','block_entity:minecraft:banner','block_entity:minecraft:sign','block_entity:minecraft:skull','entity:minecraft:cow','entity:minecraft:villager','fluid:minecraft:water','fluid:minecraft:lava'):
        assert manifest['vertexContributions'].get(name,0)>0, f'No geometry for {name}'
    assert not any('failed' in w.lower() or 'unsupported primitive' in w.lower() or 'texture state not captured' in w.lower() for w in manifest['coverage']['warnings'])
print(json.dumps({'frames':frames,'meshes':len(scene['meshes']),'images':len(scene.get('images',[])),'glbBytes':len(data),'warnings':manifest['coverage']['warnings'],'sha256':hashlib.sha256(data).hexdigest()},indent=2))
print('PASS: game capture geometry, embedded resources, animation structure'+(', Create fixture special models, mobs and fluids' if a.create_fixture else ''))
