// Only merge within a claim or a scene. Scene speech also carries its speaker.
export function mergeCitationRanges(references) {
  const groups = [];
  for (const ref of [...references].sort((a, b) => a.start - b.start)) {
    const current = groups.at(-1);
    if (!current || ref.start > current.end + 1 || ref.speaker !== current.target.speaker) {
      groups.push({start:ref.start, end:ref.end, target:ref, members:[ref]});
      continue;
    }
    current.end = Math.max(current.end, ref.end);
    current.members.push(ref);
    if (ref.type === 'visual' && current.target.type !== 'visual') current.target = ref;
  }
  return groups;
}
