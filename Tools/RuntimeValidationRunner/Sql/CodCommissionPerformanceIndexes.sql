-- Apply during a low-activity window so DDL is not blocked by long-lived transactions.
SET @has_cod_returnshipments_index := (
    SELECT COUNT(*)
    FROM information_schema.statistics
    WHERE table_schema = 'lcs_hr'
      AND table_name = 'cod_returnshipments'
      AND index_name = 'idx_cod_returnshipments_period_dest'
);

SET @cod_returnshipments_sql := IF(
    @has_cod_returnshipments_index = 0,
    'ALTER TABLE lcs_hr.cod_returnshipments ADD INDEX idx_cod_returnshipments_period_dest (Year, Month, Arvl_Dest)',
    'SELECT ''idx_cod_returnshipments_period_dest already exists'' AS Info'
);

PREPARE cod_returnshipments_stmt FROM @cod_returnshipments_sql;
EXECUTE cod_returnshipments_stmt;
DEALLOCATE PREPARE cod_returnshipments_stmt;

SET @has_cod_upfront_index := (
    SELECT COUNT(*)
    FROM information_schema.statistics
    WHERE table_schema = 'lcs_hr'
      AND table_name = 'cod_upfront_nov'
      AND index_name = 'idx_cod_upfront_match'
);

SET @cod_upfront_sql := IF(
    @has_cod_upfront_index = 0,
    'ALTER TABLE lcs_hr.cod_upfront_nov ADD INDEX idx_cod_upfront_match (CN_NUMBER, ARVL_DEST, COUR_DATE)',
    'SELECT ''idx_cod_upfront_match already exists'' AS Info'
);

PREPARE cod_upfront_stmt FROM @cod_upfront_sql;
EXECUTE cod_upfront_stmt;
DEALLOCATE PREPARE cod_upfront_stmt;
