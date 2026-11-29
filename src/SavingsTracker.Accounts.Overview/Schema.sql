create table if not exists ov_cash (
    account_id text primary key,
    amount    integer not null,
    currency  text    not null
);

create table if not exists ov_security (
    account_id  text    not null,
    isin       text    not null,
    owned      integer not null,
    total_cost integer not null,
    total_sold integer not null,
    dividends  integer not null,
    currency   text    not null,
    primary key (account_id, isin)
);
