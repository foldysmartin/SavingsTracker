create table if not exists ca_cash (
    account_id text    primary key,
    amount     integer not null,
    currency   text    not null
);
