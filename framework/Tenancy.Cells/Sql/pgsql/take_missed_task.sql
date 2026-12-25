delete from framework.tenant_missed_tasks
where tenant_id = @tenant_id and task = @task
returning due_at
