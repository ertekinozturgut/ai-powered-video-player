import test from 'node:test';
import assert from 'node:assert/strict';
import { mergeCitationRanges } from '../src/VideoAtlas.Web/wwwroot/js/citation-ranges.mjs';

const ref = (start, end, text, type = 'transcript') => ({start, end, type, texts:[text]});

test('joins touching, overlapping and one-second gaps in chronological order', () => {
  const ranges = mergeCitationRanges([
    ref(20, 24, 'C'), ref(2, 4, 'A'), ref(11, 20, 'B'), ref(0, 10, 'A'), ref(25.01, 30, 'D')
  ]);
  assert.deepEqual(ranges.map(r => [r.start, r.end]), [[0, 24], [25.01, 30]]);
  assert.equal(ranges[0].members.length, 4);
  assert.equal(ranges[0].target.start, 0);
});

test('keeps the earliest seek time and links mixed sources to their first frame', () => {
  const frame = ref(11, 20, 'Frame', 'visual');
  const [range] = mergeCitationRanges([frame, ref(0, 10, 'Speech')]);
  assert.deepEqual([range.start, range.end], [0, 20]);
  assert.equal(range.target, frame);
  assert.deepEqual(range.members.flatMap(r => r.texts), ['Speech', 'Frame']);
});

test('adjacent scene quotes merge only while the same speaker is talking', () => {
  const refs = ['S1', 'S1', 'S2', 'S1'].map((speaker, i) => ({
    speaker, start: i * 3, end: i * 3 + 2, text: 'Yes'
  }));
  const groups = mergeCitationRanges(refs);
  assert.deepEqual(groups.map(g => [g.start, g.end]), [[0, 5], [6, 8], [9, 11]]);
  assert.equal(groups[0].members.map(r => r.text).join(' '), 'Yes Yes');
});
