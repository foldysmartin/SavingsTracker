create table if not exists er_snapshot (
    on_date text not null,
    quote   text not null,
    rate    text not null,
    primary key (on_date, quote)
);

create index if not exists ix_er_on_date on er_snapshot (on_date);

-- Default rates, so an amount in another currency can be converted before the first refresh. Their
-- old date lets the first refresh still download, and conversions read only the latest date.
insert into er_snapshot (on_date, quote, rate)
select '2000-01-01', defaults.quote, defaults.rate
from (
    select 'EUR' as quote, '1' as rate
    union all select 'USD', '1.10'
    union all select 'SEK', '11.00'
    union all select 'GBP', '0.85'
) as defaults
where not exists (select 1 from er_snapshot);
