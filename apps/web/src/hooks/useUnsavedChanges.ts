import { createContext, useCallback, useContext, useEffect, useId } from 'react';
import { useBeforeUnload } from 'react-router-dom';
export const DraftContext = createContext<{
  register: (id: string, dirty: boolean) => void;
  dirty: boolean;
  isDirty: () => boolean;
}>({ register: () => {}, dirty: false, isDirty: () => false });
export const leaveMessage = 'Leave with unsaved changes?';
export function useUnsavedChanges(dirty: boolean) {
  const { register } = useContext(DraftContext);
  const id = useId();
  useEffect(() => {
    register(id, dirty);
    return () => register(id, false);
  }, [dirty, id, register]);
  useBeforeUnload(
    useCallback(
      (event: BeforeUnloadEvent) => {
        if (dirty) {
          event.preventDefault();
          event.returnValue = '';
        }
      },
      [dirty],
    ),
  );
  return useCallback(() => register(id, false), [id, register]);
}

export function useConfirmDiscard() {
  const { isDirty } = useContext(DraftContext);
  return () => !isDirty() || window.confirm(leaveMessage);
}
