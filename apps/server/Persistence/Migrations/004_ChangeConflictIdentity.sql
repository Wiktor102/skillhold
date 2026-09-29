ALTER TABLE library_change_log ADD COLUMN conflict_id TEXT NULL;

UPDATE library_change_log
   SET conflict_id = (
       SELECT c.conflict_id
        FROM library_conflicts c
        WHERE c.resolution_operation_id = library_change_log.operation_id
        LIMIT 1)
 WHERE kind = 'conflict-resolved'
   AND EXISTS (
       SELECT 1 FROM library_conflicts c
        WHERE c.resolution_operation_id = library_change_log.operation_id);
