-- kind is 'savings' or 'current' and is written only by this module's register methods.
create table if not exists ov_cash (
    account_id text    primary key,
    kind       text    not null,
    amount     integer not null,
    currency   text    not null
);

-- The version of the last message applied to an account. An account without a row, from before
-- versions were stored, has version 1.
create table if not exists ov_version (
    account_id text    primary key,
    version    integer not null
);

create table if not exists ov_security (
    account_id  text    not null,
    isin       text    not null,
    owned      integer not null,
    total_cost integer not null,
    total_sold integer not null,
    dividends  integer not null,
    currency   text    not null,
    name       text    not null,
    -- price and price_currency are null for a security without a quote.
    price          text,
    price_currency text,
    value_security integer not null,
    value_account  integer not null,
    primary key (account_id, isin)
);
