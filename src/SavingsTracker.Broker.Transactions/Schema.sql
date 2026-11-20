create table if not exists tx_broker (
    broker_id text primary key,
    version   integer not null
);

create table if not exists tx_transaction (
    id          integer primary key,
    broker_id   text    not null,
    occurred_on text    not null,
    kind        text    not null,
    isin        text    not null default '',
    quantity    integer,
    unit_price  integer,
    amount      integer,
    currency    text    not null,
    fee         integer,
    tax         integer,
    adr_fee     integer,
    version     integer not null
);

create unique index if not exists ux_tx_natural
    on tx_transaction (broker_id, occurred_on, kind, isin);
