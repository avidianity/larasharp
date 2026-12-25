insert into framework.tenant_missed_tasks as missed (tenant_id, task, due_at)
values (@tenant_id, @task, @due_at)
on conflict (tenant_id, task) do update set due_at = greatest(missed.due_at, excluded.due_at)
