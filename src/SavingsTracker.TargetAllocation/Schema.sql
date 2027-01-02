-- The target share of each category, for every user. share is an exact fraction of 1 written as text.
-- The five rows add up to 1; save checks it.
create table if not exists ta_target (
    category text primary key,
    share    text not null
);

-- The target until one is saved. A saved share is left alone.
insert into ta_target (category, share)
values ('Cash', '1'), ('Bonds', '0'), ('Stocks', '0'), ('Gold', '0'), ('Cta', '0')
on conflict (category) do nothing;
