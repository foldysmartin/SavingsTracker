create table if not exists ca_cash (
    user_name    text    not null,
    account_name text    not null,
    amount       integer not null,
    currency     text    not null,
    primary key (user_name, account_name)
);

-- An account without a row has version 1: a new account, or one from before versions were stored.
create table if not exists ca_version (
    user_name    text    not null,
    account_name text    not null,
    version      integer not null,
    primary key (user_name, account_name)
);
