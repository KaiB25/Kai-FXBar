"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const P = require("../plugin/presets.js");

const T = 254016000000;
const xml = `<?xml version="1.0" encoding="UTF-8"?>
<PremiereData Version="3">
	<Tree ObjectID="1" ClassID="x" Version="1"><RootBin ObjectRef="2"/></Tree>
	<BinTreeItem ObjectID="2" ClassID="b" Version="4"><TreeItemBase Version="4"><Name>Root</Name></TreeItemBase><Items Version="1"><Item Index="0" ObjectRef="3"/></Items></BinTreeItem>
	<BinTreeItem ObjectID="3" ClassID="b" Version="4"><TreeItemBase Version="4"><Name>Presets</Name></TreeItemBase><Items Version="1"><Item Index="0" ObjectRef="4"/><Item Index="1" ObjectRef="20"/></Items></BinTreeItem>
	<TreeItem ObjectID="4" ClassID="t" Version="3"><TreeItemBase Version="4"><Name>Kai-ZIn105</Name><Data ObjectRef="5"/></TreeItemBase></TreeItem>
	<FilterPresetItem ObjectID="5" ClassID="f" Version="2"><FilterPresets Version="1"><FilterPreset Index="0" ObjectRef="6"/></FilterPresets></FilterPresetItem>
	<FilterPreset ObjectID="6" ClassID="p" Version="3"><Component ObjectRef="7"/><MediaType>228cda18-3625-4d2d-951e-348879e4ed93</MediaType><Description>Zoom &amp; in</Description><Type>0</Type><FilterMatchName>AE.ADBE Geometry2</FilterMatchName><AnchorInPoint>${14 * T}</AnchorInPoint><AnchorOutPoint>${15 * T}</AnchorOutPoint></FilterPreset>
	<VideoFilterComponent ObjectID="7" ClassID="c" Version="9"><Component Version="7"><DisplayName>Transform</DisplayName><Params Version="1"><Param Index="0" ObjectRef="8"/><Param Index="1" ObjectRef="9"/><Param Index="2" ObjectRef="10"/></Params></Component></VideoFilterComponent>
	<PointComponentParam ObjectID="8" ClassID="q" Version="4"><Name>Position</Name><ParameterControlType>6</ParameterControlType><Keyframes></Keyframes><IsTimeVarying>false</IsTimeVarying><StartKeyframe>-91445760000000000,0.5:0.25,0,0,0,0,0,0,5,4</StartKeyframe></PointComponentParam>
	<VideoComponentParam ObjectID="9" ClassID="v" Version="10"><Name>Scale Height</Name><ParameterControlType>2</ParameterControlType><Keyframes>${14 * T},100.,5,4,0,0.1,0,0.1;${15 * T},105.,0,0,0,0,0,0;</Keyframes><IsTimeVarying>true</IsTimeVarying><StartKeyframe>-91445760000000000,100.,0,0,0,0,0,0</StartKeyframe></VideoComponentParam>
	<ArbVideoComponentParam ObjectID="10" ClassID="a" Version="3"><Name>Curve</Name><StartKeyframeValue Encoding="base64">AAAA</StartKeyframeValue></ArbVideoComponentParam>
	<TreeItem ObjectID="20" ClassID="t" Version="3"><TreeItemBase Version="4"><Name>Voice</Name><Data ObjectRef="21"/></TreeItemBase></TreeItem>
	<FilterPresetItem ObjectID="21" ClassID="f" Version="2"><FilterPresets Version="1"><FilterPreset Index="0" ObjectRef="22"/></FilterPresets></FilterPresetItem>
	<FilterPreset ObjectID="22" ClassID="p" Version="3"><Component ObjectRef="23"/><MediaType>80b8e3d5-6dca-4195-aefb-cb5f407ab009</MediaType><Type>0</Type><FilterMatchName>1eee85a7</FilterMatchName><AnchorInPoint>0</AnchorInPoint><AnchorOutPoint>${T}</AnchorOutPoint></FilterPreset>
	<AudioFilterComponent ObjectID="23" ClassID="c" Version="4"><AudioComponent Version="3"><Component Version="7"><DisplayName>Dynamics</DisplayName><Params Version="1"></Params></Component></AudioComponent></AudioFilterComponent>
</PremiereData>`;

test("parsePresets walks the bin tree, effects, params and keyframes", () => {
  const list = P.parsePresets(xml);
  assert.equal(list.length, 2);
  const zin = list[0];
  assert.equal(zin.name, "Kai-ZIn105");
  assert.equal(zin.bin, "Presets");
  assert.equal(zin.kind, "video");
  assert.equal(zin.description, "Zoom & in");
  const effect = zin.effects[0];
  assert.equal(effect.matchName, "AE.ADBE Geometry2");
  assert.equal(effect.displayName, "Transform");
  assert.equal(effect.params.length, 3);
  assert.deepEqual(P.parseValue(effect.params[0].start), { kind: "point", x: 0.5, y: 0.25 });
  assert.equal(effect.params[1].keyframes.length, 2);
  assert.equal(effect.params[1].keyframes[0].interp, 5);
  assert.equal(effect.params[2].arb, true);
  assert.equal(list[1].kind, "audio");
});

test("parseValue: numbers, bools, colours", () => {
  assert.deepEqual(P.parseValue("23."), { kind: "number", value: 23 });
  assert.deepEqual(P.parseValue("-64"), { kind: "number", value: -64 });
  assert.deepEqual(P.parseValue("false"), { kind: "bool", value: false });
  assert.deepEqual(P.parseValue("18374812927787048448"), { kind: "color", a: 255, r: 115, g: 255, b: 158 });
});

test("keyframeOffset: scale stretches, anchors keep distance", () => {
  const effect = { type: 0, anchorIn: 14 * T, anchorOut: 15 * T };
  assert.equal(P.keyframeOffset(effect, 15 * T, 4 * T), 4 * T);           // scale: end -> clip end
  assert.equal(P.keyframeOffset({ ...effect, type: 1 }, 14.5 * T, 4 * T), 0.5 * T);
  assert.equal(P.keyframeOffset({ ...effect, type: 2 }, 14.5 * T, 4 * T), 3.5 * T);
});

test("audio presets: channel variants grouped, picked by clip layout", () => {
  const fx = (displayName, channelType, matchName) => ({ mediaType: P.AUDIO, displayName, channelType, matchName: matchName || displayName });
  const preset = { effects: [fx("Hard Limiter", 1), fx("Hard Limiter", 0), fx("Hard Limiter", 2), fx("DeNoise", 1), fx("DeNoise", 0), fx("DeNoise", 2),
    fx("Volume", 1, "Internal Volume Stereo"), fx("Volume", 0, "Internal Volume"), fx("Volume", 2, "Internal Volume")] };
  const groups = P.audioEffects(preset);
  assert.deepEqual(groups.map((g) => g.displayName + ":" + g.variants.map((v) => v.channelType).join("")), ["Hard Limiter:102", "DeNoise:102", "Volume:102"]);
  assert.equal(P.pickVariant(groups[0], 0).channelType, 0);
  assert.equal(P.pickVariant({ variants: [fx("X", 0), fx("X", 2)] }, 1).channelType, 0);
  assert.equal(P.isAudioIntrinsic(groups[2].variants[0]), true);
  assert.equal(P.isAudioIntrinsic(groups[0].variants[0]), false);
  assert.equal(P.channelTypeFromMatchName("Internal Volume Stereo"), 1);
  assert.equal(P.channelTypeFromMatchName("Internal Volume Mono"), 0);
  assert.equal(P.channelTypeFromMatchName("Internal Volume 5.1"), 2);
});
