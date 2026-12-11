import { useCallback, useMemo, useState } from 'react';
import { insertPoint, movePoint, readRoute, samePoint, writeRoute, type RoutePoint } from './route';

/**
 * The planned route (the last one is kept in a cookie), whether the route tool is on (clicks on points edit the route
 * instead of opening meteograms) and whether it is being drawn (a line follows the cursor from its last point).
 * With the tool on, a click on a point starts the route, adds the next point, on the first point closes it, on the last
 * point again ends the drawing; a finished route is continued by a click on its last point.
 */
export function useRoute() {
  const [route, setRoute] = useState<RoutePoint[]>(readRoute);
  const [editing, setEditingState] = useState(false);
  const [drawing, setDrawing] = useState(false);

  const setEditing = useCallback((on: boolean) => {
    setEditingState(on);
    setDrawing(false);
  }, []);

  const update = useCallback((next: RoutePoint[]) => {
    writeRoute(next);
    setRoute(next);
  }, []);

  /** Click on a point of the map; false = the click was not used (e.g. an aerodrome may then open its meteogram). */
  const click = useCallback((p: RoutePoint): boolean => {
    const last = route[route.length - 1];
    if (!drawing) {
      if (route.length === 0) {
        update([p]);
        setDrawing(true);
        return true;
      }
      if (samePoint(p, last)) {
        setDrawing(true);
        return true;
      }
      return false;
    }
    if (samePoint(p, last)) {
      setDrawing(false);
      return true;
    }
    update([...route, p]);
    // back at the start: the route is closed
    if (route.length >= 2 && samePoint(p, route[0])) setDrawing(false);
    return true;
  }, [route, drawing, update]);

  const finish = useCallback(() => setDrawing(false), []);

  /** A point of the route dragged onto another aerodrome or turn point. */
  const move = useCallback((index: number, p: RoutePoint) => {
    const next = movePoint(route, index, p);
    if (next) update(next);
  }, [route, update]);

  /** A point dragged from the middle of a leg: inserted before the index. */
  const insert = useCallback((index: number, p: RoutePoint) => {
    const next = insertPoint(route, index, p);
    if (next) update(next);
  }, [route, update]);

  /** Removes a point; two equal points coming next to each other are merged (e.g. A–B–A without B is only A). */
  const remove = useCallback((index: number) => {
    const next = route.filter((_, i) => i !== index).filter((p, i, all) => i === 0 || !samePoint(p, all[i - 1]));
    update(next);
    if (next.length === 0) setDrawing(false);
  }, [route, update]);

  const clear = useCallback(() => {
    update([]);
    setDrawing(false);
  }, [update]);

  return useMemo(
    () => ({ route, editing, setEditing, drawing, click, finish, move, insert, remove, clear }),
    [route, editing, setEditing, drawing, click, finish, move, insert, remove, clear],
  );
}

export type RouteState = ReturnType<typeof useRoute>;
