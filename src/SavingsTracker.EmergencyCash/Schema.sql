-- Emergency cash per user in SEK minor units. A user without a row has none.
create table if not exists ec_emergency_cash (
    user_name text    primary key,
    amount    integer not null check (amount >= 0)
);
