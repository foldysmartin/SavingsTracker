create table if not exists tx_transaction (
    id          integer primary key,
    account_id   text    not null,
    occurred_on text    not null,
    kind        text    not null,
    isin        text    not null default '',
    quantity    integer,
    unit_price  text,
    amount      integer,
    currency    text    not null,
    fee         integer,
    tax         integer,
    adr_fee     integer,
    version     integer not null
);

create unique index if not exists ux_tx_natural
    on tx_transaction (account_id, occurred_on, kind, isin);

-- An account's version is the highest version among its rows, so no two rows of an
-- account may share one.
create unique index if not exists ux_tx_version
    on tx_transaction (account_id, version);

-- The version is derived from the rows, so no counter table exists in this schema.
drop table if exists tx_account;
