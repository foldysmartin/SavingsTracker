create table if not exists er_snapshot (
    on_date text not null,
    quote   text not null,
    rate    text not null,
    primary key (on_date, quote)
);

create index if not exists ix_er_on_date on er_snapshot (on_date);
