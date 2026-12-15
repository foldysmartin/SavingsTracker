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
    account_id text    not null,
    isin       text    not null,
    owned      integer not null,
    value_sek  integer not null,
    primary key (account_id, isin)
);

-- Cash per account in minor units of the account currency, with the value in SEK minor units.
create table if not exists al_cash (
    account_id text    primary key,
    amount     integer not null,
    currency   text    not null,
    value_sek  integer not null
);
