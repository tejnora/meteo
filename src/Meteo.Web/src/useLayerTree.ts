import { useCallback, useMemo, useState } from 'react';
import type { LayerInfo } from './api/types';
import { groupLayers, isSliceGroup, sliceHeight, sliceRepresentative, type Selection } from './useSelection';

type TreeItem = { kind: 'group'; group: string } | { kind: 'layer'; layer: LayerInfo };

/**
 * Keyboard navigation of the layer tree in the panel: ↑/↓ walk over the visible items (group headers and the layers of
 * expanded groups); on a layer it becomes the selected layer, on a group header only the header is highlighted.
 * On a group header ← collapses and → expands it (→ on an expanded group goes to its first layer).
 * On a slice (ridge forecast) ↑/↓ change its height by one step; beyond the highest/lowest they leave the group.
 */
export function useLayerTree(
  layers: LayerInfo[] | undefined, selection: Selection, collapsed: ReadonlySet<string>, toggleGroup: (group: string) => void,
) {
  /** Group header under the keyboard cursor; null = the cursor is on the selected layer. */
  const [cursorGroup, setCursorGroup] = useState<string | null>(null);

  const items = useMemo<TreeItem[]>(
    () => groupLayers(layers ?? []).flatMap(([group, ls]): TreeItem[] => [
      { kind: 'group', group },
      // slices at different heights are one item (the height is chosen by a slider)
      ...(collapsed.has(group) ? [] : (isSliceGroup(ls) ? [sliceRepresentative(ls, selection.layer?.id)] : ls).map((layer): TreeItem => ({ kind: 'layer', layer }))),
    ]),
    [layers, collapsed, selection.layer?.id],
  );

  const current = selection.layer;
  const position = useMemo(() => {
    const group = cursorGroup ?? (current && collapsed.has(current.group) ? current.group : null); // hidden layer → its header
    return items.findIndex((it) => (group ? it.kind === 'group' && it.group === group : it.kind === 'layer' && it.layer.id === current?.id));
  }, [items, cursorGroup, current, collapsed]);

  const goTo = useCallback(
    (item: TreeItem | undefined) => {
      if (!item) return;
      if (item.kind === 'group') setCursorGroup(item.group);
      else {
        setCursorGroup(null);
        selection.setLayer(item.layer.id);
      }
    },
    [selection],
  );

  const move = useCallback(
    (delta: 1 | -1) => {
      // a slice: ↑ = one step higher, ↓ = one step lower
      if (!cursorGroup && current && layers) {
        const group = layers.filter((l) => l.group === current.group);
        if (isSliceGroup(group)) {
          const heights = group.map(sliceHeight).sort((a, b) => a - b);
          const next = heights[heights.indexOf(sliceHeight(current)) - delta];
          if (next != null) {
            selection.setLayer(group.find((l) => sliceHeight(l) === next)!.id);
            return;
          }
        }
      }
      goTo(items[position + delta]);
    },
    [cursorGroup, current, layers, selection, goTo, items, position],
  );

  /** ←/→ on a group header; returns false when the cursor is on a layer (the caller changes the hour). */
  const horizontal = useCallback(
    (delta: 1 | -1) => {
      if (!cursorGroup) return false;
      const open = !collapsed.has(cursorGroup);
      if (delta < 0 && open) toggleGroup(cursorGroup);
      else if (delta > 0 && !open) toggleGroup(cursorGroup);
      else if (delta > 0 && open) goTo(items[position + 1]);
      return true;
    },
    [cursorGroup, collapsed, toggleGroup, goTo, items, position],
  );

  /** Mouse: a click on a header toggles it and puts the cursor there; a click on a layer selects it. */
  const clickGroup = useCallback((group: string) => { setCursorGroup(group); toggleGroup(group); }, [toggleGroup]);
  const clickLayer = useCallback((id: string) => { setCursorGroup(null); selection.setLayer(id); }, [selection]);

  return { cursorGroup, move, horizontal, clickGroup, clickLayer };
}
