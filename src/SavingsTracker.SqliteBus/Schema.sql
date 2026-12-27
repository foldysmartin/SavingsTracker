create table if not exists mq_message (
    id        integer primary key autoincrement,
    type      text not null,
    payload   text not null,
    sent_at   text not null default current_timestamp,
    error     text,          -- null while pending
    failed_at text
);
