update framework.failed_jobs
set queue = @target || substr(queue, length(@source) + 1)
where payload ->> 'isolation' = @tenant and queue ^@ @source
