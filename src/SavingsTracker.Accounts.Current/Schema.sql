create table if not exists ca_cash (
    account_id text    primary key,
    amount     integer not null,
    currency   text    not null
);

-- An account without a row has version 1: a new account, or one from before versions were stored.
create table if not exists ca_version (
    account_id text    primary key,
    version    integer not null
);
