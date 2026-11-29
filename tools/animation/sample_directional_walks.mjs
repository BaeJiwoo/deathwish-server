// Sample original FBX tracks without requiring an editor license.
import fs from 'node:fs';
import { pathToFileURL } from 'node:url';
const [loaderPath, inputDirectory, output, selection = 'walk'] = process.argv.slice(2);
const { FBXLoader } = await import(pathToFileURL(loaderPath));
const names = ['Hips', 'LeftUpLeg', 'LeftLeg', 'LeftFoot', 'LeftToeBase', 'RightUpLeg', 'RightLeg', 'RightFoot', 'RightToeBase'];
const directions = ['forward', 'forward right', 'right', 'backward right', 'backward', 'backward left', 'left', 'forward left'];
const result = [];
const groups = selection === 'actions'
    ? [['run', 'ShooterRun'], ['walk crouching', 'ShooterCrouchWalk'], ['sprint', 'ShooterSprint']]
    : [['walk', 'ShooterWalk']];
const sources = groups.flatMap(([prefix, name]) => directions.map(direction => ({
    direction, source: `${prefix} ${direction}`, resource: name + suffix(direction)
})));
if (selection === 'actions') {
    sources.push({source: 'idle crouching aiming', resource: 'ShooterCrouchIdle'});
}
function suffix(direction) {
    return direction === 'forward' ? '' : direction.split(' ').map(word => word[0].toUpperCase() + word.slice(1)).join('');
}
for (const {direction, source, resource} of sources) {
    const bytes = fs.readFileSync(`${inputDirectory}/${source}.fbx`);
    const model = new FBXLoader().parse(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength), '');
    const clip = model.animations[0];
    const tracks = names.map(name => clip.tracks.find(t => t.name === `mixamorig${name}.quaternion`).createInterpolant());
    const hips = clip.tracks.find(t => t.name === 'mixamorigHips.position').createInterpolant();
    const start = Array.from(hips.evaluate(0));
    const end = Array.from(hips.evaluate(clip.duration));
    const frames = [];
    for (let frame = 0; frame <= 30; frame++) {
        const phase = frame / 30;
        const position = Array.from(hips.evaluate(phase * clip.duration));
        const rotations = tracks.map(t => {
            const q = Array.from(t.evaluate(phase * clip.duration));
            // Unity FBX import reflects X: quaternion Y/Z change sign.
            return [q[0], -q[1], -q[2], q[3]];
        });
        frames.push({ rotations, position: [
            -(position[0] - start[0] - (end[0] - start[0]) * phase) / 100,
            position[1] / 100 - 0.9514,
            (position[2] - start[2] - (end[2] - start[2]) * phase) / 100
        ] });
    }
    result.push({ direction, source, resource, duration: clip.duration, frames });
}
fs.writeFileSync(output, JSON.stringify(result));
