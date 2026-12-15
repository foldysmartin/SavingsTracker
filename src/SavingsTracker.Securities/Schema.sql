create table if not exists se_security (
    isin       text primary key,
    name       text not null,
    ticker     text not null,   -- primary listing ticker used for the quote lookup
    exch_code  text not null,   -- OpenFIGI exchange code of the primary listing
    currency   text,            -- SEK | USD | EUR | GBP; null when the security has no quote
    checked_on text not null,   -- yyyy-MM-dd of the last fetch
    category   text             -- Cash | Bonds | Stocks | Gold | Cta; null when uncategorised
);

create table if not exists se_price (
    isin    text not null references se_security (isin),
    on_date text not null,      -- fetch date
    price   text not null,      -- Price, 6 dp invariant text
    primary key (isin, on_date)
);

create index if not exists ix_se_checked_on on se_security (checked_on);
