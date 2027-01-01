-- Price and category per ISIN, whether or not any account holds it. price and price_currency are
-- null until a price arrives; category is null while the security is uncategorised.
create table if not exists al_security (
    isin           text primary key,
    category       text,
    price          text,
    price_currency text
);

-- Shares held per account and ISIN, with the value in SEK minor units.
create table if not exists al_position (
    user_name    text    not null,
    account_name text    not null,
    isin         text    not null,
    owned        integer not null,
    value_sek    integer not null,
    primary key (user_name, account_name, isin)
);

-- Cash per account in minor units of the account currency, with the value in SEK minor units.
create table if not exists al_cash (
    user_name    text    not null,
    account_name text    not null,
    amount       integer not null,
    currency     text    not null,
    value_sek    integer not null,
    primary key (user_name, account_name)
);
