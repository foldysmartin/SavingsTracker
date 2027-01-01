-- Every user who has had an account created. Rows are never removed.
create table if not exists us_user (
    user_name text primary key
);
