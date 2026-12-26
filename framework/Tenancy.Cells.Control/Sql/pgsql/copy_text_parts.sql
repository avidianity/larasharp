select
    format('pg_ts_config %s', maps.mapcfg),
    'mapping of search configuration',
    format('%s: %s, %s', maps.mapcfg::regconfig, maps.maptokentype, maps.mapseqno),
    maps.mapdict::regdictionary::text
from pg_ts_config_map as maps
where maps.mapcfg >= 16384
